using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Inventory.Infrastructure.Persistence.Models;

namespace ProductsFlow.Inventory.Infrastructure.Persistence.Configurations;

/// <summary>
/// Сопоставляет InventoryRow с существующей таблицей inventory.
/// </summary>
internal sealed class InventoryRowConfiguration : IEntityTypeConfiguration<InventoryRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<InventoryRow> builder)
    {
        builder.ToTable("inventory");
        builder.HasKey(row => row.ProductId).HasName("inventory_pkey");
        builder.Property(row => row.ProductId).HasColumnName("product_id").ValueGeneratedNever();
        builder.Property(row => row.Quantity).HasColumnName("quantity");
        builder.Property(row => row.Reserved).HasColumnName("reserved");
        builder.Property(row => row.Version).HasColumnName("version").HasDefaultValue(1L);
    }
}
