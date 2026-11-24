using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Catalog.Infrastructure.Persistence.Models;

namespace ProductsFlow.Catalog.Infrastructure.Persistence.Configurations;

/// <summary>
/// Сопоставляет записи с таблицей <c>product_audit_log</c>.
/// </summary>
internal sealed class ProductAuditRowConfiguration : IEntityTypeConfiguration<ProductAuditRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<ProductAuditRow> builder)
    {
        builder.ToTable("product_audit_log");
        builder.HasKey(row => row.Id).HasName("product_audit_log_pkey");
        builder.Property(row => row.Id).HasColumnName("id");
        builder.Property(row => row.ProductId).HasColumnName("product_id");
        builder.Property(row => row.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(row => row.Action).HasColumnName("action");
        builder.Property(row => row.Description).HasColumnName("description");
        builder.Property(row => row.CreatedAt).HasColumnName("created_at");
        builder.Property(row => row.Id).UseIdentityByDefaultColumn();
    }
}
