using CSharpFunctionalExtensions;
using MassTransit;
using MassTransit.EntityFrameworkCoreIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Checkout;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Domain.ValueObjects;
using ProductsFlow.Order.Infrastructure;
using ProductsFlow.Order.Infrastructure.Checkout;
using ProductsFlow.Order.Infrastructure.Transactions;
using ProductsFlow.Order.Sagas;
using ProductsFlow.Order.Sagas.Persistence;
using ProductsFlow.TestSupport.Containers;
using RabbitMQ.Client;
using LegacyPublisher = ProductsFlow.Kernel.Platform.Messaging.ICommandPublisher;
using LegacyEnvelope = ProductsFlow.Kernel.Platform.Messaging.CommandEnvelope;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверки атомарного оформления и доставки запуска саги через общий EF Core outbox.
/// </summary>
public class CheckoutSagaIntegrationTests
{
    /// <summary>
    /// Проверяет откат всех данных при отказе outbox, replay без нового quote и запуск саги после фиксации.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task CheckoutAndSagaStartShareTransactionAndReplayDoesNotQuoteAgainAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await using var rabbit = TestInfrastructure.RabbitMq();
        await Task.WhenAll(postgres.StartAsync(), rabbit.StartAsync());
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        var schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Migrations", "Order", "001_initial.sql"));
        await using (var setup = source.CreateCommand(schema)) await setup.ExecuteNonQueryAsync();

        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Warning);
        var connection = new ConnectionFactory { Uri = new Uri(rabbit.GetConnectionString()) };
        builder.Services.AddOrderInfrastructure(postgres.GetConnectionString());
        builder.Services.AddOrderSaga(postgres.GetConnectionString(),
            new Uri($"rabbitmq://{connection.HostName}:{connection.Port}/{connection.VirtualHost.TrimStart('/')}"),
            connection.UserName, connection.Password);
        builder.Services.AddOrderCheckout();
        var catalog = new QuoteProvider();
        builder.Services.AddSingleton<ICheckoutQuoteProvider>(catalog);
        builder.Services.AddSingleton<LegacyPublisher, UnusedLegacyPublisher>();
        using var host = builder.Build();
        LogContext.ConfigureCurrentLogContext(host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("MassTransit"));
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<OrderSagaDbContext>().Database.MigrateAsync();
        }
        var userId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        await using (var seed = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            var cart = await seed.Carts.GetOrCreateForUserAsync(userId);
            Assert.True(cart.AddLine(CartLineId.Create(Guid.NewGuid()).Value, ProductId.Create(productId).Value, LineQuantity.Create(2).Value, DateTimeOffset.UtcNow).IsSuccess);
            await seed.Carts.SaveAsync(cart);
            await seed.CommitAsync();
        }
        var handler = host.Services.GetRequiredService<ICommandHandler<CheckoutCommand, OrderView>>();
        var command = new CheckoutCommand(new Actor(userId, ActorRole.User), "checkout-key", "test-bearer", "test-psp-token");
        var empty = await handler.Handle(command with { Actor = new Actor(Guid.NewGuid(), ActorRole.User) }, CancellationToken.None);
        Assert.Equal("empty_cart", empty.Error.Code);
        Assert.Equal(0, catalog.Calls);
        catalog.Failure = true;
        var unavailable = await handler.Handle(command, CancellationToken.None);
        Assert.Equal("catalog_unavailable", unavailable.Error.Code);
        catalog.Failure = false;

        await using (var inject = source.CreateCommand("""
            CREATE FUNCTION order_saga.reject_checkout_outbox() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'Injected checkout outbox failure'; END $$;
            CREATE TRIGGER reject_checkout_outbox BEFORE INSERT ON order_saga."OutboxMessage"
            FOR EACH STATEMENT EXECUTE FUNCTION order_saga.reject_checkout_outbox();
            """)) await inject.ExecuteNonQueryAsync();
        await Assert.ThrowsAsync<DbUpdateException>(() => handler.Handle(command, CancellationToken.None));
        await using (var verify = source.CreateCommand("""
            SELECT (SELECT count(*) FROM orders), (SELECT count(*) FROM idempotency_keys),
                (SELECT count(*) FROM cart_lines WHERE locked_by_order_id IS NOT NULL),
                (SELECT count(*) FROM order_saga."OutboxMessage")
            """))
        await using (var reader = await verify.ExecuteReaderAsync())
        {
            Assert.True(await reader.ReadAsync());
            for (var index = 0; index < 4; index++) Assert.Equal(0L, reader.GetInt64(index));
        }
        await using (var reset = source.CreateCommand("""
            DROP TRIGGER reject_checkout_outbox ON order_saga."OutboxMessage";
            DROP FUNCTION order_saga.reject_checkout_outbox();
            """)) await reset.ExecuteNonQueryAsync();
        var beforeConcurrent = catalog.Calls;
        var concurrent = await Task.WhenAll(handler.Handle(command, CancellationToken.None), handler.Handle(command, CancellationToken.None));
        var result = concurrent[0];
        Assert.True(result.IsSuccess);
        Assert.True(concurrent[1].IsSuccess);
        Assert.Equal(result.Value.Id, concurrent[1].Value.Id);
        Assert.Equal(beforeConcurrent + 1, catalog.Calls);
        Assert.Equal(150L, Assert.Single(result.Value.Lines).UnitPriceKopecks);
        var calls = catalog.Calls;
        Assert.Equal("test-bearer", catalog.BearerToken);
        var replay = await handler.Handle(command, CancellationToken.None);
        Assert.True(replay.IsSuccess);
        Assert.Equal(result.Value.Id, replay.Value.Id);
        Assert.Equal(calls, catalog.Calls);
        var competing = await handler.Handle(command with { IdempotencyKey = "another-key" }, CancellationToken.None);
        Assert.Equal("line_locked", competing.Error.Code);
        Assert.Equal(calls, catalog.Calls);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<OrderSagaDbContext>();
            Assert.Equal(1, await database.Set<OutboxMessage>().CountAsync());
            Assert.Empty(await database.Orders.ToListAsync());
        }
        await host.StartAsync();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (true)
            {
                await using var scope = host.Services.CreateAsyncScope();
                var saga = await scope.ServiceProvider.GetRequiredService<OrderSagaDbContext>().Orders.AsNoTracking()
                    .SingleOrDefaultAsync(state => state.CorrelationId == result.Value.Id, timeout.Token);
                if (saga is not null)
                {
                    Assert.Equal("AwaitingReservation", saga.CurrentState);
                    break;
                }
                await Task.Delay(50, timeout.Token);
            }
        }
        finally { await host.StopAsync(); }
        await using var count = source.CreateCommand("SELECT count(*) FROM orders");
        Assert.Equal(1L, await count.ExecuteScalarAsync());
    }

    /// <summary>
    /// Проверяет отказ от фиктивной атомарности, если данные checkout и outbox настроены на разные базы.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task DifferentDatabasesAreRejectedBeforeOpeningTransactionAsync()
    {
        var services = new ServiceCollection();
        services.AddOrderInfrastructure("Host=localhost;Database=orders;Username=test");
        services.AddOrderSagaPersistence("Host=localhost;Database=other;Username=test");
        services.AddOrderCheckout();
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<ICheckoutTransactionFactory>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => factory.BeginAsync());
    }

    /// <summary>
    /// Имитирует авторитетный каталог и фиксирует число запросов для проверки replay.
    /// </summary>
    private sealed class QuoteProvider : ICheckoutQuoteProvider
    {
        /// <summary>
        /// Количество запросов авторитетной цены.
        /// </summary>
        public int Calls { get; private set; }
        /// <summary>
        /// Токен последнего покупателя, переданный тестом.
        /// </summary>
        public string? BearerToken { get; private set; }
        /// <summary>
        /// Признак имитации недоступного каталога.
        /// </summary>
        public bool Failure { get; set; }

        /// <inheritdoc />
        public Task<Result<long, DomainError>> GetUnitPriceKopecksAsync(Guid productId, int quantity, string bearerToken,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            BearerToken = bearerToken;
            return Task.FromResult(Failure
                ? Result.Failure<long, DomainError>(DomainError.Problem("catalog_unavailable", "Каталог недоступен"))
                : Result.Success<long, DomainError>(150));
        }
    }

    /// <summary>
    /// Защищает тест от случайного подключения старого outbox вместо MassTransit.
    /// </summary>
    private sealed class UnusedLegacyPublisher : LegacyPublisher
    {
        /// <inheritdoc />
        /// <exception cref="InvalidOperationException">Новый checkout неожиданно использует старый транспорт команд.</exception>
        public Task<bool> PublishAsync(LegacyEnvelope command, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The MassTransit checkout must not use the legacy publisher.");
    }
}
