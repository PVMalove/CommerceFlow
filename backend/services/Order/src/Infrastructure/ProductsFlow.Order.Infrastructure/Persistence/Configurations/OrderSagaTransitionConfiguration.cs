using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Order.Infrastructure.Persistence.Models;

namespace ProductsFlow.Order.Infrastructure.Persistence.Configurations;

internal sealed class OrderSagaTransitionConfiguration : IEntityTypeConfiguration<OrderSagaTransitionRow>
{
    /// <summary>
    /// Инициализирует конфигурацию сопоставления сущности EF Core.
    /// </summary>
    public OrderSagaTransitionConfiguration()
    {
    }

    /// <summary>
    /// Настраивает таблицу, столбцы, связи и ограничения модели EF Core.
    /// </summary>
    /// <param name="builder">Построитель конфигурации EF Core.</param>
    public void Configure(EntityTypeBuilder<OrderSagaTransitionRow> builder)
    {
        builder.ToTable("order_saga_transitions");
        builder.HasKey(transition => transition.Id);
        builder.HasOne<OrderRow>().WithMany().HasForeignKey(transition => transition.OrderId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Property(transition => transition.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(transition => transition.OrderId).HasColumnName("order_id");
        builder.Property(transition => transition.SagaStep).HasColumnName("saga_step");
        builder.Property(transition => transition.Status).HasColumnName("status");
    }
}
