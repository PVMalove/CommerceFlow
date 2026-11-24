using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Persistence.Postgres.EntityFramework.Models;

namespace ProductsFlow.Persistence.Postgres.EntityFramework.Configurations;

/// <summary>
/// Сопоставляет версию потока с составным первичным ключом вида и идентификатора агрегата.
/// </summary>
internal sealed class EventStreamRowConfiguration : IEntityTypeConfiguration<EventStreamRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<EventStreamRow> builder)
    {
        builder.ToTable("event_streams");
        builder.HasKey(row => new { row.AggregateType, row.AggregateId }).HasName("event_streams_pkey");
        builder.Property(row => row.AggregateType).HasColumnName("aggregate_type").HasMaxLength(200);
        builder.Property(row => row.AggregateId).HasColumnName("aggregate_id").ValueGeneratedNever();
        builder.Property(row => row.Version).HasColumnName("version");
    }
}
