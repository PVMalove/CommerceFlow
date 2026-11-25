using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Identity.Infrastructure.Persistence.Models;

namespace ProductsFlow.Identity.Infrastructure.Persistence.Configurations;

/// <summary>
/// Сопоставляет UserRow с существующей таблицей users.
/// </summary>
internal sealed class UserRowConfiguration : IEntityTypeConfiguration<UserRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<UserRow> builder)
    {
        builder.ToTable("users");
        builder.HasKey(row => row.Id).HasName("users_pkey");
        builder.Property(row => row.Id).HasColumnName("id");
        builder.Property(row => row.Email).HasColumnName("email");
        builder.Property(row => row.PasswordHash).HasColumnName("password_hash");
        builder.Property(row => row.Role).HasColumnName("role");
        builder.Property(row => row.IsActive).HasColumnName("is_active");
        builder.Property(row => row.IsDeleted).HasColumnName("is_deleted");
        builder.Property(row => row.UpdatedAt).HasColumnName("updated_at");
        builder.Property(row => row.PendingDeactivationId).HasColumnName("pending_deactivation_id");
        builder.Property(row => row.PendingReactivationId).HasColumnName("pending_reactivation_id");
        builder.Property(row => row.Version).HasColumnName("version").IsConcurrencyToken();
        builder.Property(row => row.Email).HasMaxLength(320);
        builder.Property(row => row.PasswordHash).HasMaxLength(255);
        builder.HasIndex(row => row.Email).IsUnique().HasDatabaseName("users_email_key");
    }
}
