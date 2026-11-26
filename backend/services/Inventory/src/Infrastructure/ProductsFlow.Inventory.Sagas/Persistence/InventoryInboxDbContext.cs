using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace ProductsFlow.Inventory.Worker.Persistence;

/// <summary>
/// Хранит inbox и исходящие ответы MassTransit в базе Inventory в отдельной схеме.
/// </summary>
public sealed class InventoryInboxDbContext : DbContext
{
    /// <summary>
    /// Создаёт контекст транспорта на той же базе, где хранятся остатки и резервы Inventory.
    /// </summary>
    /// <param name="options">Настройки подключения PostgreSQL.</param>
    public InventoryInboxDbContext(DbContextOptions<InventoryInboxDbContext> options) : base(options)
    {
    }

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("inventory_inbox");
        modelBuilder.AddInboxStateEntity();
        modelBuilder.AddOutboxMessageEntity();
        modelBuilder.AddOutboxStateEntity();
    }
}
