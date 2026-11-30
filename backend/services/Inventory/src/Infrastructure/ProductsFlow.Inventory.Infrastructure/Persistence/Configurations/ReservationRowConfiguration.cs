using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Inventory.Infrastructure.Persistence.Models;

namespace ProductsFlow.Inventory.Infrastructure.Persistence.Configurations;

/// <summary>
/// Сопоставляет ReservationRow с существующей таблицей reservations.
/// </summary>
internal sealed class ReservationRowConfiguration : IEntityTypeConfiguration<ReservationRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<ReservationRow> builder)
    {
        builder.ToTable("reservations");
        builder.HasKey(row => row.OrderId).HasName("reservations_pkey");
        builder.Property(row => row.OrderId).HasColumnName("order_id");
        builder.Property(row => row.Status).HasColumnName("status");
        builder.Property(row => row.ExpiresAt).HasColumnName("expires_at");
        builder.Property(row => row.CreatedAt).HasColumnName("created_at");
        builder.Property(row => row.Version).HasColumnName("version").HasDefaultValue(1L);
    }
}
