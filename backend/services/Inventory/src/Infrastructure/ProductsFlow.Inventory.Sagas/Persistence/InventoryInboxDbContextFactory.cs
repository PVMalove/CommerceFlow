using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ProductsFlow.Inventory.Worker.Persistence;

/// <summary>
/// Создаёт контекст для команд EF CLI, используя конфигурацию подключения Inventory.
/// </summary>
public sealed class InventoryInboxDbContextFactory : IDesignTimeDbContextFactory<InventoryInboxDbContext>
{
    /// <inheritdoc />
    public InventoryInboxDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Inventory")
                               ?? "Host=localhost;Database=productsflow_inventory;Username=postgres";

        var options = new DbContextOptionsBuilder<InventoryInboxDbContext>()
            .UseNpgsql(connectionString,
                postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "inventory_inbox"))
            .Options;

        return new InventoryInboxDbContext(options);
    }
}
