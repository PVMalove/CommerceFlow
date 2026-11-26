using EFCore.PostgresExtensions.Extensions;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Persistence.Postgres.EntityFramework;
using ProductsFlow.Inventory.Infrastructure.Persistence.Models;

namespace ProductsFlow.Inventory.Infrastructure.Persistence;

/// <summary>
/// Хранит данные сервиса Inventory через EF Core в общей транзакции вызывающей стороны.
/// </summary>
/// <param name="options">Параметры PostgreSQL.</param>
public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options) : DbContext(options)
{
    internal DbSet<InventoryRow> Inventory => Set<InventoryRow>();
    internal DbSet<InventoryAuditRow> Audit => Set<InventoryAuditRow>();
    internal DbSet<ReservationRow> Reservations => Set<ReservationRow>();
    internal DbSet<ReservationLineRow> ReservationLines => Set<ReservationLineRow>();

    /// <inheritdoc />
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseQueryLocks();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(InventoryDbContext).Assembly);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PostgresStorageContext).Assembly);
    }
}
