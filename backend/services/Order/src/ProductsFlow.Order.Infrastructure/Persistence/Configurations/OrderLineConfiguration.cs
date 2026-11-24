using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Order.Infrastructure.Persistence.Models;

namespace ProductsFlow.Order.Infrastructure.Persistence.Configurations;

internal sealed class OrderLineConfiguration : IEntityTypeConfiguration<OrderLineRow>
{
    /// <summary>
    /// Инициализирует конфигурацию сопоставления сущности EF Core.
    /// </summary>
    public OrderLineConfiguration()
    {
    }

    /// <summary>
    /// Настраивает таблицу, столбцы, связи и ограничения модели EF Core.
    /// </summary>
    /// <param name="builder">Построитель конфигурации EF Core.</param>
    public void Configure(EntityTypeBuilder<OrderLineRow> builder)
    {
        builder.ToTable("order_lines");
        builder.HasKey(line => line.Id);
        builder.HasOne<OrderRow>().WithMany().HasForeignKey(line => line.OrderId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(line => line.Id).HasColumnName("id");
        builder.Property(line => line.OrderId).HasColumnName("order_id");
        builder.Property(line => line.ProductId).HasColumnName("product_id");
        builder.Property(line => line.Quantity).HasColumnName("quantity");
        builder.Property(line => line.UnitPriceKopecks).HasColumnName("unit_price_kopecks");
    }
}
