using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Order.Infrastructure.Persistence.Models;

namespace ProductsFlow.Order.Infrastructure.Persistence.Configurations;

internal sealed class CartLineConfiguration : IEntityTypeConfiguration<CartLineRow>
{
    /// <summary>
    /// Инициализирует конфигурацию сопоставления сущности EF Core.
    /// </summary>
    public CartLineConfiguration()
    {
    }

    /// <summary>
    /// Настраивает таблицу, столбцы, связи и ограничения модели EF Core.
    /// </summary>
    /// <param name="builder">Построитель конфигурации EF Core.</param>
    public void Configure(EntityTypeBuilder<CartLineRow> builder)
    {
        builder.ToTable("cart_lines");
        builder.HasKey(line => line.Id);
        builder.HasIndex(line => new { line.CartId, line.ProductId }).IsUnique();
        builder.HasOne<CartRow>().WithMany().HasForeignKey(line => line.CartId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(line => line.Id).HasColumnName("id");
        builder.Property(line => line.CartId).HasColumnName("cart_id");
        builder.Property(line => line.ProductId).HasColumnName("product_id");
        builder.Property(line => line.Quantity).HasColumnName("quantity");
        builder.Property(line => line.AddedAt).HasColumnName("added_at");
        builder.Property(line => line.LockedByOrderId).HasColumnName("locked_by_order_id");
        builder.Property(line => line.UnavailableReason).HasColumnName("unavailable_reason");
    }
}
