using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Order.Infrastructure.Persistence.Models;

namespace ProductsFlow.Order.Infrastructure.Persistence.Configurations;

internal sealed class OrderConfiguration : IEntityTypeConfiguration<OrderRow>
{
    /// <summary>
    /// Инициализирует конфигурацию сопоставления сущности EF Core.
    /// </summary>
    public OrderConfiguration()
    {
    }

    /// <summary>
    /// Настраивает таблицу, столбцы, связи и ограничения модели EF Core.
    /// </summary>
    /// <param name="builder">Построитель конфигурации EF Core.</param>
    public void Configure(EntityTypeBuilder<OrderRow> builder)
    {
        builder.ToTable("orders");
        builder.HasKey(order => order.Id);
        builder.Property(order => order.Id).HasColumnName("id");
        builder.Property(order => order.UserId).HasColumnName("user_id");
        builder.Property(order => order.Status).HasColumnName("status");
        builder.Property(order => order.SagaStep).HasColumnName("saga_step");
        builder.Property(order => order.FailureReason).HasColumnName("failure_reason");
        builder.Property(order => order.CreatedAt).HasColumnName("created_at");
        builder.Property(order => order.PaymentAuthorizationId).HasColumnName("payment_authorization_id");
    }
}
