using ProductsFlow.Catalog.Domain.UnitOfWork;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Models;
using ProductsFlow.Persistence.SqlServer.EntityFramework;
using ProductsFlow.Persistence.SqlServer.EntityFramework.Models;

namespace ProductsFlow.Catalog.Persistence.SqlServer.Persistence;

/// <summary>
/// Целевой контекст MS SQL Server для write-стороны микросервиса Catalog (Event Store, Outbox, Inbox,
/// проекция <c>products</c> с <c>decimal(18,2)</c>, изображения, аудит и проекция владельцев).
/// Не содержит изменяемого per-request состояния — полностью совместим с <c>AddPooledDbContextFactory</c>.
/// </summary>
/// <param name="options">Параметры подключения MS SQL Server.</param>
public sealed class CatalogSqlServerDbContext(DbContextOptions<CatalogSqlServerDbContext> options) : DbContext(options)
{
    /// <summary>
    /// Проекция активных и деактивированных товаров.
    /// </summary>
    public DbSet<SqlServerProductRow> Products => Set<SqlServerProductRow>();

    /// <summary>
    /// Метаданные изображений товаров.
    /// </summary>
    public DbSet<SqlServerProductImageRow> Images => Set<SqlServerProductImageRow>();

    /// <summary>
    /// Журнал аудита операций над товарами.
    /// </summary>
    public DbSet<SqlServerProductAuditRow> Audit => Set<SqlServerProductAuditRow>();

    /// <summary>
    /// Локальная проекция владельцев из Identity.
    /// </summary>
    public DbSet<SqlServerOwnerRow> Owners => Set<SqlServerOwnerRow>();

    /// <summary>
    /// Журнал обработанных событий Identity (Transactional Inbox).
    /// </summary>
    public DbSet<SqlServerProcessedIdentityEventRow> ProcessedIdentityEvents =>
        Set<SqlServerProcessedIdentityEventRow>();

    /// <summary>
    /// Локальное состояние владельцев для поискового воркера.
    /// </summary>
    public DbSet<SqlServerOwnerSearchStateRow> OwnerSearchStates => Set<SqlServerOwnerSearchStateRow>();

    /// <summary>
    /// Заголовки потоков Event Sourcing.
    /// </summary>
    public DbSet<SqlServerEventStreamRow> EventStreams => Set<SqlServerEventStreamRow>();

    /// <summary>
    /// События потоков Event Sourcing.
    /// </summary>
    public DbSet<SqlServerStoredEventRow> StoredEvents => Set<SqlServerStoredEventRow>();

    /// <summary>
    /// Исходящие сообщения Transactional Outbox.
    /// </summary>
    public DbSet<SqlServerEventOutboxRow> OutboxMessages => Set<SqlServerEventOutboxRow>();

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
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CatalogSqlServerDbContext).Assembly);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SqlServerStorageContext).Assembly);
        modelBuilder.Entity<CatalogTenantMembership>(builder =>
        {
            builder.ToTable("catalog_tenant_memberships", "dbo");
            builder.HasKey(row => new { row.TenantId, row.UserId });
            builder.Property(row => row.TenantId).HasColumnName("tenant_id");
            builder.Property(row => row.UserId).HasColumnName("user_id");
        });

        modelBuilder.Entity<SqlServerProductRow>(builder =>
        {
            builder.Property(row => row.TenantId).HasColumnName("tenant_id");
            builder.HasQueryFilter(row => RequestTenantId == null || row.TenantId == RequestTenantId);
            builder.HasIndex(row => new { row.TenantId, row.IsActive, row.CreatedAt, row.Id })
                .HasDatabaseName("ix_catalog_products_tenant_created");
            builder.HasIndex(row => new { row.TenantId, row.IsActive, row.Price, row.Id })
                .HasDatabaseName("ix_catalog_products_tenant_price");
        });
        modelBuilder.Entity<SqlServerProductImageRow>(builder =>
        {
            builder.Property(row => row.TenantId).HasColumnName("tenant_id");
            builder.HasQueryFilter(row => RequestTenantId == null || row.TenantId == RequestTenantId);
        });
        modelBuilder.Entity<SqlServerProductAuditRow>(builder =>
        {
            builder.Property(row => row.TenantId).HasColumnName("tenant_id");
            builder.HasQueryFilter(row => RequestTenantId == null || row.TenantId == RequestTenantId);
        });
    }
}
