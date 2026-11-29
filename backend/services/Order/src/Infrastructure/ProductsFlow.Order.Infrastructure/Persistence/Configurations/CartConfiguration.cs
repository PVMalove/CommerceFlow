using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Order.Infrastructure.Persistence.Models;

namespace ProductsFlow.Order.Infrastructure.Persistence.Configurations;

internal sealed class CartConfiguration : IEntityTypeConfiguration<CartRow>
{
    /// <summary>
    /// Инициализирует конфигурацию сопоставления сущности EF Core.
    /// </summary>
    public CartConfiguration()
    {
    }

    /// <summary>
    /// Настраивает таблицу, столбцы, связи и ограничения модели EF Core.
    /// </summary>
    /// <param name="builder">Построитель конфигурации EF Core.</param>
    public void Configure(EntityTypeBuilder<CartRow> builder)
    {
        builder.ToTable("carts");
        builder.HasKey(cart => cart.Id);
        builder.HasIndex(cart => cart.UserId).IsUnique().HasDatabaseName("carts_user_id_key");
        builder.Property(cart => cart.Id).HasColumnName("id");
        builder.Property(cart => cart.UserId).HasColumnName("user_id");
        builder.Property(cart => cart.CreatedAt).HasColumnName("created_at");
        builder.Property(cart => cart.CartVersion).HasColumnName("cart_version");
    }
}
