using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Infrastructure.Persistence.Models;
using ProductsFlow.Persistence.Postgres.EntityFramework;

namespace ProductsFlow.Catalog.Infrastructure.Persistence;

/// <summary>
/// Stateless-контекст EF Core переходного PostgreSQL-адаптера Catalog (совместим с <c>AddPooledDbContextFactory</c>):
/// сохраняет каталог, аудит, проекцию владельцев и общий inbox/outbox в одной базе.
/// </summary>
/// <param name="options">Параметры подключения PostgreSQL (включая <c>UseQueryLocks()</c> из фабрики).</param>
public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options) : DbContext(options)
{
    internal DbSet<ProductRow> Products => Set<ProductRow>();
    internal DbSet<ProductImageRow> Images => Set<ProductImageRow>();
    internal DbSet<ProductAuditRow> Audit => Set<ProductAuditRow>();
    internal DbSet<ProcessedIdentityEventRow> ProcessedIdentityEvents => Set<ProcessedIdentityEventRow>();
    internal DbSet<OwnerRow> Owners => Set<OwnerRow>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CatalogDbContext).Assembly);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PostgresStorageContext).Assembly);
    }
}
