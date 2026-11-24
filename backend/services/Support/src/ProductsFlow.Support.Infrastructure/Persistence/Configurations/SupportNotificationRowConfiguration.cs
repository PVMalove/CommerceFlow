using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ProductsFlow.Support.Infrastructure.Persistence.Configurations;

internal sealed class SupportNotificationRowConfiguration : IEntityTypeConfiguration<SupportNotificationRow>
{
    public void Configure(EntityTypeBuilder<SupportNotificationRow> builder)
    {
        builder.ToTable("telegram_notifications");
        builder.HasKey(row => row.IntakeId);
        builder.Property(row => row.LeaseId).IsConcurrencyToken();
        builder.HasIndex(row => new { row.SentAt, row.AvailableAt });
    }
}
