using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Persistence.Postgres.EntityFramework.Models;

namespace ProductsFlow.Persistence.Postgres.EntityFramework.Configurations;

/// <summary>
/// Сопоставляет записи исходящих событий с таблицей <c>outbox_messages</c>.
/// </summary>
internal sealed class EventOutboxRowConfiguration : IEntityTypeConfiguration<EventOutboxRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<EventOutboxRow> builder)
    {
        builder.ToTable("outbox_messages");
        builder.HasKey(row => row.Id).HasName("outbox_messages_pkey");
        builder.Property(row => row.Id).HasColumnName("id");
        builder.Property(row => row.AggregateType).HasColumnName("aggregate_type");
        builder.Property(row => row.AggregateId).HasColumnName("aggregate_id");
        builder.Property(row => row.EventType).HasColumnName("event_type");
        builder.Property(row => row.Payload).HasColumnName("payload");
        builder.Property(row => row.OccurredAt).HasColumnName("occurred_at");
        builder.Property(row => row.PublishedAt).HasColumnName("published_at");
        builder.Property(row => row.Attempts).HasColumnName("attempts");
        builder.Property(row => row.NextAttemptAt).HasColumnName("next_attempt_at");
        builder.Property(row => row.TraceContext).HasColumnName("trace_context");
        builder.Property(row => row.LeaseId).HasColumnName("lease_id");
        builder.Property(row => row.Id).ValueGeneratedOnAdd();
        builder.Property(row => row.Payload).HasColumnType("jsonb");
    }
}
