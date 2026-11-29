using System.Text.Json;
using Npgsql;
using Microsoft.EntityFrameworkCore;
using OrderAggregate = ProductsFlow.Order.Domain.Aggregates.Order;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.ValueObjects;
using ProductsFlow.Order.Infrastructure.Transactions;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверки доменных правил и контрактов: OrderPersistenceIntegration.
/// </summary>
public class OrderPersistenceIntegrationTests
{
    /// <summary>
    /// Проверяет откат заказа и истории саги при конфликте строки и блокировку заказа.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task FailedOrderSaveRollsBackOrderAndSagaTransitionAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await ApplySchemaAsync(source);
        var lineId = Guid.NewGuid();
        var userId = CustomerId.Create(Guid.NewGuid()).Value;
        var now = DateTimeOffset.UtcNow;
        var first = OrderAggregate.Create(OrderId.NewId(), userId, [OrderLine.CreateFromKopecks(lineId, Guid.NewGuid(), 1, 100).Value], now).Value;
        var conflicting = OrderAggregate.Create(OrderId.NewId(), userId, [OrderLine.CreateFromKopecks(lineId, Guid.NewGuid(), 1, 100).Value], now).Value;
        await using (var unit = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            await unit.Orders.SaveAsync(first);
            await Assert.ThrowsAsync<DbUpdateException>(() => unit.Orders.SaveAsync(conflicting));
            await unit.CommitAsync();
        }
        await using (var unit = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            Assert.NotNull(await unit.Orders.GetByIdAsync(first.Id.Value));
            Assert.Null(await unit.Orders.GetByIdAsync(conflicting.Id.Value));
        }
        await using (var query = source.CreateCommand("SELECT count(*) FROM order_saga_transitions WHERE order_id = @id"))
        {
            query.Parameters.AddWithValue("id", conflicting.Id.Value);
            Assert.Equal(0L, await query.ExecuteScalarAsync());
        }
        await using (var firstLock = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        await using (var secondLock = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            Assert.NotNull(await firstLock.Orders.GetLockedByIdAsync(first.Id.Value));
            var waiting = secondLock.Orders.GetLockedByIdAsync(first.Id.Value);
            Assert.NotSame(waiting, await Task.WhenAny(waiting, Task.Delay(150)));
            await firstLock.CommitAsync();
            Assert.NotNull(await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
        }
    }

    /// <summary>
    /// Проверяет откат неуспешного сохранения корзины без изменения чужих строк.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task FailedCartSaveRestoresDeletedLinesAndKeepsOtherCartsUnchangedAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await ApplySchemaAsync(source);
        var firstUser = Guid.NewGuid();
        var secondUser = Guid.NewGuid();
        var existingLine = CartLineId.Create(Guid.NewGuid()).Value;
        var otherLine = CartLineId.Create(Guid.NewGuid()).Value;
        var now = DateTimeOffset.UtcNow;
        await using (var seed = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            var first = await seed.Carts.GetOrCreateForUserAsync(firstUser);
            Assert.True(first.AddLine(existingLine, ProductId.Create(Guid.NewGuid()).Value, LineQuantity.Create(1).Value, now).IsSuccess);
            await seed.Carts.SaveAsync(first);
            var second = await seed.Carts.GetOrCreateForUserAsync(secondUser);
            Assert.True(second.AddLine(otherLine, ProductId.Create(Guid.NewGuid()).Value, LineQuantity.Create(2).Value, now).IsSuccess);
            await seed.Carts.SaveAsync(second);
            await seed.CommitAsync();
        }
        await using (var unit = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            var first = await unit.Carts.GetLockedForUserAsync(firstUser);
            Assert.NotNull(first);
            Assert.True(first.RemoveLine(existingLine).IsSuccess);
            Assert.True(first.AddLine(otherLine, ProductId.Create(Guid.NewGuid()).Value, LineQuantity.Create(3).Value, now).IsSuccess);
            await Assert.ThrowsAsync<DbUpdateException>(() => unit.Carts.SaveAsync(first));
            await unit.CommitAsync();
        }
        await using (var verify = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            Assert.Equal(existingLine, Assert.Single((await verify.Carts.GetForUserAsync(firstUser))!.Lines).Id);
            Assert.Equal(otherLine, Assert.Single((await verify.Carts.GetForUserAsync(secondUser))!.Lines).Id);
            var owner = await verify.Carts.GetLineOwnerAsync(existingLine.Value);
            Assert.NotNull(owner);
            Assert.Equal(firstUser, owner.UserId.Value);
            Assert.Null(await verify.Carts.GetLineOwnerAsync(Guid.NewGuid()));
            Assert.True(owner.UpdateLineQuantity(existingLine, LineQuantity.Create(4).Value).IsSuccess);
            await verify.Carts.SaveAsync(owner);
            await verify.CommitAsync();
        }
        await using (var verify = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            Assert.Equal(4, Assert.Single((await verify.Carts.GetForUserAsync(firstUser))!.Lines).Quantity.Value);
        }
    }

    /// <summary>
    /// Проверяет область ключей пользователя, источники дедупликации и JSON-контракты команд саги.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task CheckoutKeysAreScopedPerUserAndSagaCommandsKeepTheirContractsAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await ApplySchemaAsync(source);
        var user = Guid.NewGuid();
        var order = Guid.NewGuid();
        var authorization = Guid.NewGuid();
        var product = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await using (var unit = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            await unit.IdempotencyKeys.SaveAsync(new(user, "key", "fingerprint", order, now));
            await unit.IdempotencyKeys.SaveAsync(new(Guid.NewGuid(), "key", "different", Guid.NewGuid(), now));
            Assert.True(await unit.ProcessedMessages.TryClaimAsync("inventory", 1));
            Assert.False(await unit.ProcessedMessages.TryClaimAsync("inventory", 1));
            Assert.True(await unit.ProcessedMessages.TryClaimAsync("payment", 1));
            await unit.SagaCommandOutbox.EnqueueAsync(order, [OrderLine.CreateFromKopecks(Guid.NewGuid(), product, 3, 100).Value]);
            await unit.SagaCommandOutbox.EnqueueAuthorizationAsync(order, 300, "success");
            await unit.SagaCommandOutbox.EnqueueReleaseAsync(order);
            await unit.SagaCommandOutbox.EnqueueAllocationAsync(order);
            await unit.SagaCommandOutbox.EnqueueCaptureAsync(order, authorization);
            await unit.SagaCommandOutbox.EnqueueVoidAsync(order, authorization);
            await unit.CommitAsync();
        }
        await using (var duplicate = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            Assert.False(await duplicate.ProcessedMessages.TryClaimAsync("inventory", 1));
            var exception = await Assert.ThrowsAsync<DbUpdateException>(() => duplicate.IdempotencyKeys.SaveAsync(new(user, "key", "other", Guid.NewGuid(), now)));
            Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(exception.InnerException).SqlState);
        }
        var payloads = new Dictionary<string, JsonElement>();
        await using (var query = source.CreateCommand("SELECT command_type, payload::text FROM reservation_outbox"))
        await using (var reader = await query.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                using var payload = JsonDocument.Parse(reader.GetString(1));
                payloads.Add(reader.GetString(0), payload.RootElement.Clone());
            }
        }
        Assert.Equal(6, payloads.Count);
        Assert.Equal(product.ToString(), payloads["inventory.reserve.v1"].GetProperty("lines")[0].GetProperty("product_id").GetString());
        Assert.Equal(300, payloads["payment.authorize.v1"].GetProperty("amount").GetInt32());
        Assert.Equal("success", payloads["payment.authorize.v1"].GetProperty("payment_method_token").GetString());
        Assert.Equal(order.ToString(), payloads["inventory.release.v1"].GetProperty("order_id").GetString());
        Assert.Equal(order.ToString(), payloads["inventory.allocate.v1"].GetProperty("order_id").GetString());
        Assert.Equal(authorization.ToString(), payloads["payment.capture.v1"].GetProperty("authorization_id").GetString());
        Assert.Equal(authorization.ToString(), payloads["payment.void.v1"].GetProperty("authorization_id").GetString());
    }

    /// <summary>
    /// Проверяет атомарное оформление и блокировку корзины при конкурентном доступе.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task CheckoutIsAtomicAndLocksTheUsersCartAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await ApplySchemaAsync(source);
        var user = Guid.NewGuid();
        var product = ProductId.Create(Guid.NewGuid()).Value;
        var lineId = CartLineId.Create(Guid.NewGuid()).Value;
        var orderId = OrderId.NewId();
        var now = DateTimeOffset.UtcNow;
        await using (var seed = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            Assert.Null(await seed.Carts.GetForUserAsync(user));
            var cart = await seed.Carts.GetOrCreateForUserAsync(user);
            Assert.True(cart.AddLine(lineId, product, LineQuantity.Create(2).Value, now).IsSuccess);
            await seed.Carts.SaveAsync(cart);
            await seed.CommitAsync();
        }
        var order = OrderAggregate.Create(orderId, CustomerId.Create(user).Value, [OrderLine.CreateFromKopecks(Guid.NewGuid(), product.Value, 2, 150).Value], now).Value;
        await using (var abandoned = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            var cart = await abandoned.Carts.GetLockedForUserAsync(user);
            Assert.NotNull(cart);
            Assert.True(cart.LockForCheckout(orderId).IsSuccess);
            await abandoned.Carts.SaveAsync(cart);
            await abandoned.Orders.SaveAsync(order);
            await abandoned.IdempotencyKeys.SaveAsync(new(user, "checkout", "fingerprint", orderId.Value, now));
            await abandoned.SagaCommandOutbox.EnqueueAsync(orderId.Value, order.Lines);
        }
        await using (var verify = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            Assert.Null(await verify.Orders.GetByIdAsync(orderId.Value));
            Assert.Null(await verify.IdempotencyKeys.GetAsync(user, "checkout"));
            var cart = await verify.Carts.GetForUserAsync(user);
            Assert.NotNull(cart);
            Assert.False(cart.HasLockedLines);
        }
        await using (var first = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        await using (var second = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            var cart = await first.Carts.GetLockedForUserAsync(user);
            Assert.NotNull(cart);
            Assert.True(cart.LockForCheckout(orderId).IsSuccess);
            await first.Carts.SaveAsync(cart);
            await first.Orders.SaveAsync(order);
            await first.IdempotencyKeys.SaveAsync(new(user, "checkout", "fingerprint", orderId.Value, now));
            await first.SagaCommandOutbox.EnqueueAsync(orderId.Value, order.Lines);
            var competing = second.Carts.GetLockedForUserAsync(user);
            Assert.NotSame(competing, await Task.WhenAny(competing, Task.Delay(150)));
            await first.CommitAsync();
            var observed = await competing;
            Assert.NotNull(observed);
            Assert.True(observed.HasLockedLines);
            Assert.True(observed.LockForCheckout(OrderId.NewId()).IsFailure);
        }
        await using var query = source.CreateCommand("SELECT (SELECT count(*) FROM carts), (SELECT count(*) FROM orders), (SELECT count(*) FROM idempotency_keys), (SELECT count(*) FROM reservation_outbox), (SELECT count(*) FROM order_saga_transitions)");
        await using var reader = await query.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        for (var i = 0; i < 5; i++) Assert.Equal(1L, reader.GetInt64(i));
    }

    /// <summary>
    /// Проверяет общую фиксацию состояния заказа, переходов саги и события завершения.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task SagaStateHistoryAndCompletedEventCommitTogetherAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await ApplySchemaAsync(source);
        var user = Guid.NewGuid();
        var confirmed = ProductId.Create(Guid.NewGuid()).Value;
        var unavailable = ProductId.Create(Guid.NewGuid()).Value;
        var now = DateTimeOffset.UtcNow;
        var order = OrderAggregate.Create(OrderId.NewId(), CustomerId.Create(user).Value, [OrderLine.CreateFromKopecks(Guid.NewGuid(), confirmed.Value, 2, 150).Value, OrderLine.CreateFromKopecks(Guid.NewGuid(), unavailable.Value, 1, 900).Value], now).Value;
        await using (var unit = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            var cart = await unit.Carts.GetOrCreateForUserAsync(user);
            cart.AddLine(CartLineId.Create(Guid.NewGuid()).Value, confirmed, LineQuantity.Create(2).Value, now);
            cart.AddLine(CartLineId.Create(Guid.NewGuid()).Value, unavailable, LineQuantity.Create(1).Value, now);
            Assert.True(cart.LockForCheckout(order.Id).IsSuccess);
            await unit.Carts.SaveAsync(cart);
            await unit.Orders.SaveAsync(order);
            await unit.SagaCommandOutbox.EnqueueAsync(order.Id.Value, order.Lines);
            await unit.CommitAsync();
        }
        await using (var unit = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            var restored = await unit.Orders.GetLockedByIdAsync(order.Id.Value);
            var cart = await unit.Carts.GetLockedByOrderAsync(order.Id.Value);
            Assert.NotNull(restored);
            Assert.NotNull(cart);
            Assert.True(restored.ApplyReservationResult(new HashSet<ProductId> { confirmed }));
            cart.ResolvePartialReservation(order.Id, new HashSet<ProductId> { confirmed });
            await unit.Orders.SaveAsync(restored);
            await unit.Carts.SaveAsync(cart);
            var authorization = PaymentAuthorizationId.Create(Guid.NewGuid()).Value;
            Assert.True(restored.ApplyAuthorizationResult(AuthorizationOutcome.Authorized, authorization));
            await unit.Orders.SaveAsync(restored);
            Assert.True(restored.ApplyAllocationResult());
            await unit.Orders.SaveAsync(restored);
            Assert.True(restored.ApplyCaptureResult(authorization, Guid.NewGuid(), now));
            await unit.Orders.SaveAsync(restored);
            await unit.Orders.SaveAsync(restored);
            await unit.CommitAsync();
        }
        await using (var verify = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            var restored = await verify.Orders.GetByIdAsync(order.Id.Value);
            var cart = await verify.Carts.GetForUserAsync(user);
            Assert.NotNull(restored);
            Assert.NotNull(cart);
            Assert.Equal(OrderStatus.Completed, restored.Status);
            Assert.Equal(300L, restored.AuthorizationAmountKopecks().Value);
            Assert.Single(restored.Lines);
            Assert.Equal("insufficient_stock", Assert.Single(cart.Lines).UnavailableReason);
        }
        await using var query = source.CreateCommand("SELECT (SELECT count(*) FROM order_saga_transitions), (SELECT count(*) FROM outbox_messages), payload FROM reservation_outbox WHERE order_id = @id");
        query.Parameters.AddWithValue("id", order.Id.Value);
        await using var reader = await query.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(5L, reader.GetInt64(0));
        Assert.Equal(1L, reader.GetInt64(1));
        using var payload = JsonDocument.Parse(reader.GetString(2));
        Assert.Equal(order.Id.Value.ToString(), payload.RootElement.GetProperty("order_id").GetString());
        Assert.Equal(2, payload.RootElement.GetProperty("lines").GetArrayLength());
    }

    private static async Task ApplySchemaAsync(NpgsqlDataSource source)
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "Migrations", "Order");
        foreach (var path in Directory.EnumerateFiles(directory, "*.sql").OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            var sql = await File.ReadAllTextAsync(path);
            await using var command = source.CreateCommand(sql);
            await command.ExecuteNonQueryAsync();
        }
    }
}
