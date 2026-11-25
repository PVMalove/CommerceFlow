using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Order.Infrastructure.Persistence.Models;

namespace ProductsFlow.Order.Infrastructure.Persistence.Configurations;

/// <summary>
/// Сопоставляет ProcessedMessageRow с существующей таблицей processed_messages.
/// </summary>
internal sealed class ProcessedMessageRowConfiguration : IEntityTypeConfiguration<ProcessedMessageRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<ProcessedMessageRow> builder)
    {
        builder.ToTable("processed_messages");
        builder.HasKey(row => new { row.Source, row.MessageId }).HasName("processed_messages_pkey");
        builder.Property(row => row.Source).HasColumnName("source");
        builder.Property(row => row.MessageId).HasColumnName("message_id");
    }
}
