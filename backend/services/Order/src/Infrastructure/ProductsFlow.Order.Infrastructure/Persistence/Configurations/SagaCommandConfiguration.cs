using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Order.Infrastructure.Persistence.Models;

namespace ProductsFlow.Order.Infrastructure.Persistence.Configurations;

internal sealed class SagaCommandConfiguration : IEntityTypeConfiguration<SagaCommandRow>
{
    /// <summary>
    /// Инициализирует конфигурацию сопоставления сущности EF Core.
    /// </summary>
    public SagaCommandConfiguration()
    {
    }

    /// <summary>
    /// Настраивает таблицу, столбцы, связи и ограничения модели EF Core.
    /// </summary>
    /// <param name="builder">Построитель конфигурации EF Core.</param>
    public void Configure(EntityTypeBuilder<SagaCommandRow> builder)
    {
        builder.Property(command => command.PublishedAt).HasColumnName("published_at");
        builder.Property(command => command.Attempts).HasColumnName("attempts");
        builder.Property(command => command.NextAttemptAt).HasColumnName("next_attempt_at");
        builder.ToTable("reservation_outbox");
        builder.HasKey(command => command.Id);
        builder.Property(command => command.Id).HasColumnName("id");
        builder.Property(command => command.OrderId).HasColumnName("order_id");
        builder.Property(command => command.CommandType).HasColumnName("command_type");
        builder.Property(command => command.Payload).HasColumnName("payload").HasColumnType("jsonb");
    }
}
