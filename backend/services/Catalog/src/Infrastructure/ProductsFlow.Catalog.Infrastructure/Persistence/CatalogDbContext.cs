using ProductsFlow.Catalog.Domain.UnitOfWork;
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

    /// <summary>Реестр разрешённых членств Catalog.</summary>
    public DbSet<CatalogTenantMembership> TenantMemberships => Set<CatalogTenantMembership>();

    internal Guid? RequestTenantId
    {
        get;
        set;
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        RequestTenantId = null;
        base.Dispose();
    }

    /// <inheritdoc />
    public override ValueTask DisposeAsync()
    {
        RequestTenantId = null;
        return base.DisposeAsync();
    }

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CatalogDbContext).Assembly);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PostgresStorageContext).Assembly);
        modelBuilder.Entity<CatalogTenantMembership>(builder =>
        {
            builder.ToTable("catalog_tenant_memberships");
            builder.HasKey(row => new { row.TenantId, row.UserId });
            builder.Property(row => row.TenantId).HasColumnName("tenant_id");
            builder.Property(row => row.UserId).HasColumnName("user_id");
        });

        modelBuilder.Entity<ProductRow>(builder =>
        {
            builder.Property(row => row.TenantId).HasColumnName("tenant_id");
            builder.HasQueryFilter(row => RequestTenantId == null || row.TenantId == RequestTenantId);
            builder.HasIndex(row => new { row.TenantId, row.IsActive, row.CreatedAt, row.Id })
                .HasDatabaseName("ix_catalog_products_tenant_created");
            builder.HasIndex(row => new { row.TenantId, row.IsActive, row.Price, row.Id })
                .HasDatabaseName("ix_catalog_products_tenant_price");
        });
        modelBuilder.Entity<ProductImageRow>(builder =>
        {
            builder.Property(row => row.TenantId).HasColumnName("tenant_id");
            builder.HasQueryFilter(row => RequestTenantId == null || row.TenantId == RequestTenantId);
        });
        modelBuilder.Entity<ProductAuditRow>(builder =>
        {
            builder.Property(row => row.TenantId).HasColumnName("tenant_id");
            builder.HasQueryFilter(row => RequestTenantId == null || row.TenantId == RequestTenantId);
        });
    }
}
