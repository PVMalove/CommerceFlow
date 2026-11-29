using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ProductsFlow.Support.Infrastructure.Persistence.Configurations;

internal sealed class TelegramWebhookUpdateRowConfiguration : IEntityTypeConfiguration<TelegramWebhookUpdateRow>
{
    public void Configure(EntityTypeBuilder<TelegramWebhookUpdateRow> builder)
    {
        builder.ToTable("telegram_webhook_updates");
        builder.HasKey(row => row.UpdateId);
        builder.Property(row => row.UpdateId)
            .HasColumnName("update_id")
            .ValueGeneratedNever();
        builder.Property(row => row.Payload)
            .HasColumnName("payload")
            .HasColumnType("jsonb")
            .IsRequired();
        builder.Property(row => row.ReceivedAt)
            .HasColumnName("received_at")
            .IsRequired();
        builder.Property(row => row.ProcessedAt)
            .HasColumnName("processed_at");
        builder.Property(row => row.LeaseId)
            .HasColumnName("lease_id")
            .IsConcurrencyToken();
        builder.Property(row => row.AvailableAt)
            .HasColumnName("available_at")
            .IsRequired();
        builder.Property(row => row.Attempts)
            .HasColumnName("attempts")
            .HasDefaultValue(0);
        builder.HasIndex(row => new { row.AvailableAt, row.UpdateId })
            .HasDatabaseName("ix_telegram_webhook_updates_due")
            .HasFilter("processed_at IS NULL");
    }
}
