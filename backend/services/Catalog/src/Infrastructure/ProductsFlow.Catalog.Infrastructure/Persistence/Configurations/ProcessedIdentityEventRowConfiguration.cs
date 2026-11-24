using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Catalog.Infrastructure.Persistence.Models;

namespace ProductsFlow.Catalog.Infrastructure.Persistence.Configurations;

/// <summary>
/// Сопоставляет inbox Identity с таблицей, совместимой по ключу с Python worker.
/// </summary>
internal sealed class ProcessedIdentityEventRowConfiguration : IEntityTypeConfiguration<ProcessedIdentityEventRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<ProcessedIdentityEventRow> builder)
    {
        builder.ToTable("processed_messages");
        builder.HasKey(row => row.MessageId).HasName("processed_messages_pkey");
        builder.Property(row => row.MessageId).HasColumnName("message_id").ValueGeneratedNever();
        builder.Property(row => row.EventType).HasColumnName("event_type");
        builder.Property(row => row.ProcessedAt).HasColumnName("processed_at");
        builder.Property(row => row.TraceContext).HasColumnName("trace_context");
    }
}
