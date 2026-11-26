using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Identity.Infrastructure.Persistence.Models;

namespace ProductsFlow.Identity.Infrastructure.Persistence.Configurations;

/// <summary>
/// Сопоставляет UserAuditRow с существующей таблицей user_audit_logs.
/// </summary>
internal sealed class UserAuditRowConfiguration : IEntityTypeConfiguration<UserAuditRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<UserAuditRow> builder)
    {
        builder.ToTable("user_audit_logs");
        builder.HasKey(row => row.Id).HasName("user_audit_logs_pkey");
        builder.Property(row => row.Id).HasColumnName("id");
        builder.Property(row => row.UserId).HasColumnName("user_id");
        builder.Property(row => row.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(row => row.Action).HasColumnName("action");
        builder.Property(row => row.Description).HasColumnName("description");
        builder.Property(row => row.Id).ValueGeneratedOnAdd();
    }
}
