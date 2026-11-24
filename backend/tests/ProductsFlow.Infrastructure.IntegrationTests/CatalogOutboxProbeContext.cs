using Microsoft.EntityFrameworkCore;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Сопоставляет проверяемые столбцы outbox с отдельным EF-контекстом интеграционного теста.
/// </summary>
/// <param name="options">Параметры подключения к проверяемой базе Catalog.</param>
internal sealed class CatalogOutboxProbeContext(DbContextOptions<CatalogOutboxProbeContext> options) : DbContext(options)
{
    internal DbSet<CatalogOutboxProbeRow> Events => Set<CatalogOutboxProbeRow>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var row = modelBuilder.Entity<CatalogOutboxProbeRow>();
        row.ToTable("outbox_messages");
        row.HasKey(value => value.Id);
        row.Property(value => value.Id).HasColumnName("id");
        row.Property(value => value.AggregateId).HasColumnName("aggregate_id");
        row.Property(value => value.EventType).HasColumnName("event_type");
        row.Property(value => value.PublishedAt).HasColumnName("published_at");
        row.Property(value => value.Attempts).HasColumnName("attempts");
        row.Property(value => value.NextAttemptAt).HasColumnName("next_attempt_at");
    }
}
