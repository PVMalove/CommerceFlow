using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Catalog.Infrastructure.Persistence.Models;

namespace ProductsFlow.Catalog.Infrastructure.Persistence.Configurations;

/// <summary>
/// Сопоставляет записи с таблицей <c>owner_read_model</c>.
/// </summary>
internal sealed class OwnerRowConfiguration : IEntityTypeConfiguration<OwnerRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<OwnerRow> builder)
    {
        builder.Property(row => row.RoleVersion).HasColumnName("role_version");
        builder.Property(row => row.ActivityVersion).HasColumnName("activity_version");
        builder.ToTable("owner_read_model");
        builder.HasKey(row => row.UserId).HasName("owner_read_model_pkey");
        builder.Property(row => row.UserId).HasColumnName("user_id").ValueGeneratedNever();
        builder.Property(row => row.Role).HasColumnName("role");
        builder.Property(row => row.IsActive).HasColumnName("is_active");
        builder.Property(row => row.LastAppliedOutboxId).HasColumnName("last_applied_outbox_id");
    }
}
