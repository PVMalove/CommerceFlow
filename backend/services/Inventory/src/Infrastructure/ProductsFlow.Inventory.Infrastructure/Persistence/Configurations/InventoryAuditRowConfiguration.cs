using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Inventory.Infrastructure.Persistence.Models;

namespace ProductsFlow.Inventory.Infrastructure.Persistence.Configurations;

/// <summary>
/// Сопоставляет InventoryAuditRow с существующей таблицей inventory_audit_log.
/// </summary>
internal sealed class InventoryAuditRowConfiguration : IEntityTypeConfiguration<InventoryAuditRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<InventoryAuditRow> builder)
    {
        builder.ToTable("inventory_audit_log");
        builder.HasKey(row => row.Id).HasName("inventory_audit_log_pkey");
        builder.Property(row => row.Id).HasColumnName("id");
        builder.Property(row => row.ProductId).HasColumnName("product_id");
        builder.Property(row => row.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(row => row.Action).HasColumnName("action");
        builder.Property(row => row.Description).HasColumnName("description");
        builder.Property(row => row.Id).ValueGeneratedOnAdd();
        builder.Property(row => row.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp without time zone");
    }
}
