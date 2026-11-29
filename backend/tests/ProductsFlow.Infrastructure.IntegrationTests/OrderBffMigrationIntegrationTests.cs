using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Order.Domain.ValueObjects;
using ProductsFlow.Order.Host.Migrator;
using ProductsFlow.Order.Infrastructure.Transactions;
using ProductsFlow.Order.Persistence.Postgres;
using ProductsFlow.Order.Sagas.Persistence;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Интеграционные тесты Testcontainers (PostgreSQL) для миграции <c>002_bff_checkout_and_cart_version.sql</c>,
/// версионирования <c>carts.cart_version</c>, поиска по <c>idempotency_keys.key_uuid</c>
/// и двухступенчатой компактизации/очистки <see cref="PostgresOrderIdempotencyRetentionPruner"/>.
/// </summary>
public sealed class OrderBffMigrationIntegrationTests
{
    /// <summary>
    /// Проверяет идемпотентный прогон <see cref="OrderMigrationRunner"/>, обновление <c>cart_version</c>,
    /// поиск по <c>key_uuid</c>, 7-дневную компактизацию и 90-дневное удаление записей <c>idempotency_keys</c>.
    /// </summary>
    [Fact]
    public async Task MigrationRunnerAndIdempotencyCompactionWorkEndToEndOnPostgres()
    {
        await using var postgres = TestInfrastructure.PostgreSql("order_bff_test");
        await postgres.StartAsync();

        var connectionString = postgres.GetConnectionString();
        await using var dataSource = NpgsqlDataSource.Create(connectionString);

        var migratorOptions = new StaticOptionsMonitor<OrderMigratorOptions>(new OrderMigratorOptions
        {
            SagaConnectionString = connectionString,
            InitialScriptPath = Path.Combine(AppContext.BaseDirectory, "Migrations", "Order", "001_initial.sql"),
            CommandTimeoutSeconds = 30
        });
        var runner = new OrderMigrationRunner(
            dataSource,
            new SimpleSagaDbContextFactory(connectionString),
            migratorOptions,
            NullLogger<OrderMigrationRunner>.Instance);

        // Двойной прогон мигратора обязан быть строго идемпотентным.
        await runner.MigrateAsync();
        await runner.MigrateAsync();

        var userId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        Guid versionAfterAdd;

        // 1. Проверяем сохранение и смену carts.cart_version при мутации корзины.
        await using (var unit = await PostgresCheckoutUnitOfWork.BeginAsync(dataSource))
        {
            var cart = await unit.Carts.GetOrCreateForUserAsync(userId);
            var initialVersion = cart.Version;
            cart.AddLine(CartLineId.NewId(), ProductId.Create(productId).Value, LineQuantity.Create(2).Value, DateTimeOffset.UtcNow);
            Assert.NotEqual(initialVersion, cart.Version);
            versionAfterAdd = cart.Version;
            await unit.Carts.SaveAsync(cart);
            await unit.CommitAsync();
        }

        await using (var unit = await PostgresCheckoutUnitOfWork.BeginAsync(dataSource))
        {
            var loaded = await unit.Carts.GetForUserAsync(userId);
            Assert.NotNull(loaded);
            Assert.Equal(versionAfterAdd, loaded!.Version);
        }

        // 2. Вставляем 3 записи idempotency_keys: свежую (1д), для компактизации (10д) и для удаления (95д).
        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var freshKey = Guid.NewGuid();
        var compactKey = Guid.NewGuid();
        var expiredKey = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        await using (var unit = await PostgresCheckoutUnitOfWork.BeginAsync(dataSource))
        {
            await unit.IdempotencyKeys.SaveAsync(new IdempotencyKeyRecord(
                userId, freshKey.ToString("D"), "v1-fp", orderId, now.AddDays(-1),
                freshKey, 2, "hmac-fresh", "v1", "default"));
            await unit.IdempotencyKeys.SaveAsync(new IdempotencyKeyRecord(
                userId, compactKey.ToString("D"), "v1-fp", orderId, now.AddDays(-10),
                compactKey, 2, "hmac-to-compact", "v1", "default"));
            await unit.IdempotencyKeys.SaveAsync(new IdempotencyKeyRecord(
                userId, expiredKey.ToString("D"), "v1-fp", orderId, now.AddDays(-95),
                expiredKey, 2, "hmac-to-delete", "v1", "default"));
            await unit.CommitAsync();
        }

        // 3. Запускаем двухступенчатый pruner.
        var pruner = new PostgresOrderIdempotencyRetentionPruner(
            dataSource,
            new StaticOptionsMonitor<OrderIdempotencyRetentionOptions>(new OrderIdempotencyRetentionOptions
            {
                CompactAfterDays = 7,
                DeleteAfterDays = 90
            }),
            new FixedTimeProvider(now));

        var affected = await pruner.PruneAsync(now.AddDays(-7), batchSize: 100);
        Assert.True(affected >= 2);

        await using (var unit = await PostgresCheckoutUnitOfWork.BeginAsync(dataSource))
        {
            var fresh = await unit.IdempotencyKeys.GetByUuidAsync(userId, freshKey);
            Assert.NotNull(fresh);
            Assert.Equal("hmac-fresh", fresh!.RequestFingerprintV2);
            Assert.Null(fresh.CompactedAt);

            var compacted = await unit.IdempotencyKeys.GetByUuidAsync(userId, compactKey);
            Assert.NotNull(compacted);
            Assert.Equal(orderId, compacted!.OrderId);
            Assert.Null(compacted.RequestFingerprintV2);
            Assert.NotNull(compacted.CompactedAt);

            var deleted = await unit.IdempotencyKeys.GetByUuidAsync(userId, expiredKey);
            Assert.Null(deleted);
        }
    }

    private sealed class SimpleSagaDbContextFactory(string connectionString) : IDbContextFactory<OrderSagaDbContext>
    {
        public OrderSagaDbContext CreateDbContext()
        {
            var builder = new DbContextOptionsBuilder<OrderSagaDbContext>()
                .UseNpgsql(connectionString);
            return new OrderSagaDbContext(builder.Options);
        }
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
