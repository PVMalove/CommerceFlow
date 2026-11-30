using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Inventory.Infrastructure;
using ProductsFlow.Inventory.Domain.UnitOfWork;
using System.Text.Json;
using Npgsql;
using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Inventory.Domain.Entities;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Inventory.Infrastructure.Transactions;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Persistence.Postgres.Inbox;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверки доменных правил и контрактов: InventoryPersistenceIntegration.
/// </summary>
public class InventoryPersistenceIntegrationTests
{
    /// <summary>
    /// Проверяет атомарность остатка и аудита с outbox и защиту от избыточного резервирования.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task InventoryUpdatesAuditAndOutboxAtomicallyAndPreventsOversellingAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await ApplySchemaAsync(source);
        await using var services = new ServiceCollection()
            .AddInventoryInfrastructure(postgres.GetConnectionString())
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var factory = services.GetRequiredService<IInventoryUnitOfWorkFactory>();
        var productId = Guid.NewGuid();

        await using (var abandoned = await factory.BeginAsync())
        {
            Assert.True(await abandoned.Inventory.CreateZeroAsync(productId));
            Assert.True((await abandoned.Inventory.AdjustAsync(productId, 5, "rollback"))!.Value.IsSuccess);
        }
        await using (var verify = await factory.BeginAsync())
        {
            Assert.Null(await verify.Inventory.GetByProductIdAsync(productId));
        }

        await using (var setup = await factory.BeginAsync(actorId: "operator"))
        {
            Assert.True(await setup.Inventory.CreateZeroAsync(productId));
            Assert.False(await setup.Inventory.CreateZeroAsync(productId));
            Assert.True((await setup.Inventory.AdjustAsync(productId, 5, "delivery"))!.Value.IsSuccess);
            await setup.CommitAsync();
        }
        await using (var first = await factory.BeginAsync())
        await using (var second = await factory.BeginAsync())
        {
            Assert.True((await first.Inventory.ReserveAsync(productId, 4))!.Value.IsSuccess);
            var competing = second.Inventory.ReserveAsync(productId, 4);
            Assert.NotSame(competing, await Task.WhenAny(competing, Task.Delay(150)));
            await first.CommitAsync();
            var rejected = await competing;
            Assert.Equal("insufficient_available_stock", rejected!.Value.Error.Code);
            await second.RollbackAsync();
        }
        await using (var verify = await factory.BeginAsync())
        {
            var inventory = await verify.Inventory.GetByProductIdAsync(productId);
            Assert.NotNull(inventory);
            Assert.Equal(5, inventory.Quantity);
            Assert.Equal(4, inventory.Reserved);
            Assert.Equal("negative_stock_adjustment", (await verify.Inventory.AdjustAsync(productId, -2, "invalid"))!.Value.Error.Code);
        }
        await using var query = source.CreateCommand("SELECT (SELECT count(*) FROM inventory_audit_log), (SELECT count(*) FROM outbox_messages), (SELECT actor_user_id FROM inventory_audit_log LIMIT 1)");
        await using var reader = await query.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(1L, reader.GetInt64(0));
        Assert.Equal(1L, reader.GetInt64(1));
        Assert.Equal("operator", reader.GetString(2));
    }

    /// <summary>
    /// Проверяет блокировки резерва и транзакционное сохранение его событий.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task ReservationUsesRowLocksAndPersistsEventsWithItsChangesAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await ApplySchemaAsync(source);
        await using var services = new ServiceCollection()
            .AddInventoryInfrastructure(postgres.GetConnectionString())
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var factory = services.GetRequiredService<IInventoryUnitOfWorkFactory>();
        var now = DateTimeOffset.UtcNow;
        var orderId = Guid.NewGuid();
        var reservation = Reservation.Create(orderId, [ReservationLine.Create(Guid.NewGuid(), Guid.NewGuid(), 1, ReservationLineStatus.Confirmed).Value], 15, now.AddMinutes(-20));
        await using (var setup = await factory.BeginAsync())
        {
            Assert.True(await setup.Reservations.TryCreateAsync(reservation));
            Assert.False(await setup.Reservations.TryCreateAsync(reservation));
            await setup.CommitAsync();
        }
        await using (var first = await factory.BeginAsync())
        await using (var second = await factory.BeginAsync())
        {
            var claimed = Assert.Single(await first.Reservations.ClaimExpiredAsync(now, 10));
            Assert.Empty(await second.Reservations.ClaimExpiredAsync(now, 10));
            Assert.True(claimed.Release(ReservationReleaseReason.Expired, now).IsSuccess);
            await first.Reservations.SaveAsync(claimed);
            // No commit: both state and outgoing event must roll back.
        }
        await using (var verify = await factory.BeginAsync())
        {
            var restored = await verify.Reservations.GetByOrderIdAsync(orderId);
            Assert.NotNull(restored);
            Assert.Equal(ReservationStatus.Active, restored.Status);
            Assert.Single(restored.Lines);
            Assert.True(restored.Allocate(now.AddMinutes(-10)).IsSuccess);
            await verify.Reservations.SaveAsync(restored);
            await verify.CommitAsync();
        }
        await using var query = source.CreateCommand("SELECT event_type FROM outbox_messages ORDER BY id");
        await using var reader = await query.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal("inventory.reserved.v1", reader.GetString(0));
        Assert.True(await reader.ReadAsync());
        Assert.Equal("inventory.allocated.v1", reader.GetString(0));
        Assert.False(await reader.ReadAsync());
    }

    /// <summary>
    /// Проверяет общую транзакцию inbox, изменения остатка, аудита и outbox.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task InboxClaimInventoryMutationAuditAndOutboxShareTransactionAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await ApplySchemaAsync(source);
        await using var services = new ServiceCollection()
            .AddInventoryInfrastructure(postgres.GetConnectionString())
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var factory = services.GetRequiredService<IInventoryUnitOfWorkFactory>();
        var productId = Guid.NewGuid();
        await using (var setup = await factory.BeginAsync())
        {
            await setup.Inventory.CreateZeroAsync(productId);
            await setup.CommitAsync();
        }
        using var payload = JsonDocument.Parse("{}");
        var command = new CommandEnvelope(Guid.NewGuid(), "inventory.adjust.v1", Guid.NewGuid(), "test", payload.RootElement.Clone());
        var processor = new CommandProcessor(new PostgresCommandTransactionFactory(source));
        var calls = 0;
        async Task HandleAsync(ICommandTransaction transaction, CommandEnvelope _, CancellationToken ct)
        {
            calls++;
            var db = Assert.IsAssignableFrom<IPostgresCommandTransaction>(transaction);
            var scopeFactory = services.GetRequiredService<PostgresInventoryUnitOfWorkFactory>();
            await using var unit = await scopeFactory.AttachAsync(db.Connection, db.Transaction, ct, actorId: "admin");
            Assert.True((await unit.Inventory.AdjustAsync(productId, 3, "correction", ct))!.Value.IsSuccess);
            if (calls == 1)
                throw new InvalidOperationException("Simulated failure after write");
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => processor.ProcessAsync(command, null, HandleAsync));
        await processor.ProcessAsync(command, null, HandleAsync);
        await processor.ProcessAsync(command, null, HandleAsync);
        Assert.Equal(2, calls);
        await using var verify = source.CreateCommand("SELECT quantity, (SELECT count(*) FROM inventory_audit_log), (SELECT count(*) FROM outbox_messages), (SELECT count(*) FROM inbox_messages) FROM inventory WHERE product_id = @id");
        verify.Parameters.AddWithValue("id", productId);
        await using var reader = await verify.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(3, reader.GetInt32(0));
        Assert.Equal(1L, reader.GetInt64(1));
        Assert.Equal(1L, reader.GetInt64(2));
        Assert.Equal(1L, reader.GetInt64(3));
    }

    /// <summary>
    /// Проверяет перенос старого остатка, повторный запуск миграции и отсечение партиций.
    /// </summary>
    [Fact]
    public async Task PartitionMigrationPreservesExistingStockAndPrunesByProductIdAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await ApplyScriptAsync(source, "001_initial.sql");
        const string productId = "be5933df-9f4e-4f66-8f77-dc7a74b75f46";
        await using (var seed = source.CreateCommand(
            $"INSERT INTO inventory (product_id, quantity, reserved) VALUES ('{productId}', 12, 7)"))
        {
            await seed.ExecuteNonQueryAsync();
        }

        await ApplySchemaAsync(source);
        await ApplySchemaAsync(source);

        await using (var read = source.CreateCommand(
            $"SELECT quantity, reserved, tableoid::regclass::text FROM inventory WHERE product_id = '{productId}'"))
        await using (var reader = await read.ExecuteReaderAsync())
        {
            Assert.True(await reader.ReadAsync());
            Assert.Equal(12, reader.GetInt32(0));
            Assert.Equal(7, reader.GetInt32(1));
            Assert.StartsWith("inventory_p", reader.GetString(2));
            Assert.False(await reader.ReadAsync());
        }

        await using var count = source.CreateCommand("SELECT count(*) FROM pg_partition_tree('inventory') WHERE isleaf");
        Assert.Equal(8L, await count.ExecuteScalarAsync());

        await using var explain = source.CreateCommand(
            $"EXPLAIN (FORMAT JSON) SELECT * FROM inventory WHERE product_id = '{productId}'");
        using var plan = JsonDocument.Parse(Assert.IsType<string>(await explain.ExecuteScalarAsync()));
        var relation = plan.RootElement[0].GetProperty("Plan").GetProperty("Relation Name").GetString();
        Assert.StartsWith("inventory_p", relation);
    }

    private static async Task ApplySchemaAsync(NpgsqlDataSource source)
    {
        await ApplyScriptAsync(source, "001_initial.sql");
        await ApplyScriptAsync(source, "002_partition_inventory.sql");
    }

    private static async Task ApplyScriptAsync(NpgsqlDataSource source, string scriptName)
    {
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Migrations", "Inventory", scriptName));
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }
}
