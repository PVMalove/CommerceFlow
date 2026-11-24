using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ProductsFlow.Support.Infrastructure.Persistence.Configurations;

internal sealed class TelegramGrantRowConfiguration : IEntityTypeConfiguration<TelegramGrantRow>
{
    public void Configure(EntityTypeBuilder<TelegramGrantRow> builder)
    {
        builder.ToTable("telegram_grants");
        builder.HasKey(row => row.CodeHash);
        builder.HasIndex(row => row.ChatId).IsUnique();
        builder.HasIndex(row => row.ExpiresAt);
    }
}
