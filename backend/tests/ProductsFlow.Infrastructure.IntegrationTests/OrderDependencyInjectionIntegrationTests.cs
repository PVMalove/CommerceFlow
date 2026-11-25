using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Domain.Repositories;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.ValueObjects;
using ProductsFlow.Order.Infrastructure;
using ProductsFlow.Order.Infrastructure.Outbox;
using ProductsFlow.Order.Infrastructure.Persistence;
using ProductsFlow.Order.Infrastructure.Repositories;
using ProductsFlow.Order.Infrastructure.Transactions;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверки доменных правил и контрактов: OrderDependencyInjectionIntegration.
/// </summary>
public class OrderDependencyInjectionIntegrationTests
{
    /// <summary>
    /// Проверяет запрет записи и блокирующего чтения без активной транзакции.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task ScopedRepositoriesRejectWritesAndLocksWithoutTransactionAsync()
    {
        var services = new ServiceCollection();
        services.AddOrderInfrastructure("Host=localhost;Database=unused;Username=unused;Password=unused");
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var carts = scope.ServiceProvider.GetRequiredService<ICartRepository>();
        var orders = scope.ServiceProvider.GetRequiredService<IOrderRepository>();
        var keys = scope.ServiceProvider.GetRequiredService<IIdempotencyKeyRepository>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => carts.GetOrCreateForUserAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await carts.GetLockedForUserAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await orders.GetLockedByIdAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => keys.SaveAsync(new(Guid.NewGuid(), "key", "fingerprint", Guid.NewGuid(), DateTimeOffset.UtcNow)));
    }

    /// <summary>
    /// Проверяет фабрику DI, общий откат EF/SQL, подмену репозитория и trace context.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task FactoryResolvesAndEfAndSqlShareTransactionAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        var services = new ServiceCollection();
        services.AddSingleton<ICommandPublisher, TestCommandPublisher>();
        services.AddOrderInfrastructure(postgres.GetConnectionString());
        var resolvedCarts = 0;
        services.AddScoped<ICartRepository>(scope =>
        {
            resolvedCarts++;
            return new PostgresCartRepository(scope.GetRequiredService<OrderDbContext>());
        });
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        var source = provider.GetRequiredService<NpgsqlDataSource>();
        var schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Migrations", "Order", "001_initial.sql"));
        await using (var command = source.CreateCommand(schema))
        {
            await command.ExecuteNonQueryAsync();
        }
        Assert.NotNull(provider.GetRequiredService<PostgresSagaOutboxPublisher>());
        var factory = provider.GetRequiredService<ICheckoutUnitOfWorkFactory>();
        Assert.Same(provider.GetRequiredService<PostgresCheckoutUnitOfWorkFactory>(), factory);
        var userId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        ICartRepository abandonedCarts;
        await using (var abandoned = await factory.BeginAsync())
        {
            abandonedCarts = abandoned.Carts;
            await abandoned.Carts.GetOrCreateForUserAsync(userId);
            await abandoned.IdempotencyKeys.SaveAsync(new(userId, "checkout", "fingerprint", orderId, now));
        }
        await using (var verify = await factory.BeginAsync())
        {
            Assert.NotSame(abandonedCarts, verify.Carts);
            Assert.Null(await verify.Carts.GetForUserAsync(userId));
            Assert.Null(await verify.IdempotencyKeys.GetAsync(userId, "checkout"));
            await verify.Carts.GetOrCreateForUserAsync(userId);
            await verify.IdempotencyKeys.SaveAsync(new(userId, "checkout", "fingerprint", orderId, now));
            await verify.CommitAsync();
        }
        await using (var verify = await factory.BeginAsync())
        {
            Assert.NotNull(await verify.Carts.GetForUserAsync(userId));
            Assert.Equal(orderId, (await verify.IdempotencyKeys.GetAsync(userId, "checkout"))?.OrderId);
        }
        Assert.Equal(3, resolvedCarts);

        var concreteFactory = provider.GetRequiredService<PostgresCheckoutUnitOfWorkFactory>();
        var productId = ProductId.Create(Guid.NewGuid()).Value;
        var authorizationId = PaymentAuthorizationId.Create(Guid.NewGuid()).Value;
        var order = global::ProductsFlow.Order.Domain.Aggregates.Order.Create(OrderId.NewId(), CustomerId.Create(userId).Value,
            [OrderLine.CreateFromKopecks(Guid.NewGuid(), productId.Value, 1, 100).Value], now).Value;
        await using (var unit = await concreteFactory.BeginAsync("trace-123"))
        {
            Assert.True(await unit.ProcessedMessages.TryClaimAsync("inventory", 1));
            Assert.True(order.ApplyReservationResult(new HashSet<ProductId> { productId }));
            Assert.True(order.ApplyAuthorizationResult(AuthorizationOutcome.Authorized, authorizationId));
            Assert.True(order.ApplyAllocationResult());
            Assert.True(order.ApplyCaptureResult(authorizationId, Guid.NewGuid(), now));
            await unit.Orders.SaveAsync(order);
            await unit.CommitAsync();
        }
        await using (var unit = await concreteFactory.BeginAsync())
        {
            Assert.False(await unit.ProcessedMessages.TryClaimAsync("inventory", 1));
        }
        await using var traceQuery = source.CreateCommand("SELECT trace_context FROM outbox_messages WHERE aggregate_id = @order");
        traceQuery.Parameters.AddWithValue("order", order.Id.Value);
        Assert.Equal("trace-123", await traceQuery.ExecuteScalarAsync());
    }

    private sealed class TestCommandPublisher : ICommandPublisher
    {
        /// <summary>
        /// Публикует сообщение и возвращает подтверждение транспорта.
        /// </summary>
        /// <param name="command">Конверт команды с ключами корреляции и дедупликации.</param>
        /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
        /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — <c>true</c> после подтверждённой отправки; <c>false</c> при неподтверждённой или немаршрутизируемой публикации.</returns>
        public Task<bool> PublishAsync(CommandEnvelope command, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }
}
