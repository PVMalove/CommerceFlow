using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Persistence.Postgres.EntityFramework.Models;

namespace ProductsFlow.Persistence.Postgres.EntityFramework.Configurations;

/// <summary>
/// Сохраняет уникальность номера и идентичности события; история не зависит от строк проекции.
/// </summary>
internal sealed class StoredEventRowConfiguration : IEntityTypeConfiguration<StoredEventRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<StoredEventRow> builder)
    {
        builder.ToTable("event_store_events");
        builder.HasKey(row => new { row.AggregateType, row.AggregateId, row.Version })
            .HasName("event_store_events_pkey");
        builder.Property(row => row.AggregateType).HasColumnName("aggregate_type").HasMaxLength(200);
        builder.Property(row => row.AggregateId).HasColumnName("aggregate_id").ValueGeneratedNever();
        builder.Property(row => row.Version).HasColumnName("version").ValueGeneratedNever();
        builder.Property(row => row.EventId).HasColumnName("event_id").ValueGeneratedNever();
        builder.Property(row => row.EventType).HasColumnName("event_type").HasMaxLength(200);
        builder.Property(row => row.Data).HasColumnName("data").HasColumnType("jsonb");
        builder.Property(row => row.OccurredAt).HasColumnName("occurred_at");
        builder.Property(row => row.ActorId).HasColumnName("actor_id");
        builder.Property(row => row.TraceContext).HasColumnName("trace_context");
        builder.HasIndex(row => row.EventId).IsUnique().HasDatabaseName("event_store_events_event_id_key");
        builder.HasOne<EventStreamRow>().WithMany().HasForeignKey(row => new { row.AggregateType, row.AggregateId })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
