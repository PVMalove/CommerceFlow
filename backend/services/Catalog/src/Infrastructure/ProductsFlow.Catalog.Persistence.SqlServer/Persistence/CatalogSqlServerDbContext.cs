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

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CatalogSqlServerDbContext).Assembly);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SqlServerStorageContext).Assembly);
    }
}
