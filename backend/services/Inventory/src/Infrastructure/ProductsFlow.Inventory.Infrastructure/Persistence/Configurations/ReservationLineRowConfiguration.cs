using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Inventory.Infrastructure.Persistence.Models;

namespace ProductsFlow.Inventory.Infrastructure.Persistence.Configurations;

/// <summary>
/// Сопоставляет ReservationLineRow с существующей таблицей reservation_lines.
/// </summary>
internal sealed class ReservationLineRowConfiguration : IEntityTypeConfiguration<ReservationLineRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<ReservationLineRow> builder)
    {
        builder.ToTable("reservation_lines");
        builder.HasKey(row => row.Id).HasName("reservation_lines_pkey");
        builder.Property(row => row.Id).HasColumnName("id");
        builder.Property(row => row.ReservationId).HasColumnName("reservation_id");
        builder.Property(row => row.ProductId).HasColumnName("product_id");
        builder.Property(row => row.Quantity).HasColumnName("quantity");
        builder.Property(row => row.Status).HasColumnName("status");
        builder.HasOne<ReservationRow>().WithMany().HasForeignKey(row => row.ReservationId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
