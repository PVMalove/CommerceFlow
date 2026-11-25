using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Infrastructure.Persistence.Configurations;

internal sealed class IdempotencyKeyConfiguration : IEntityTypeConfiguration<IdempotencyKeyRecord>
{
    /// <summary>
    /// Инициализирует конфигурацию сопоставления сущности EF Core.
    /// </summary>
    public IdempotencyKeyConfiguration()
    {
    }

    /// <summary>
    /// Настраивает таблицу, столбцы, связи и ограничения модели EF Core.
    /// </summary>
    /// <param name="builder">Построитель конфигурации EF Core.</param>
    public void Configure(EntityTypeBuilder<IdempotencyKeyRecord> builder)
    {
        builder.ToTable("idempotency_keys");
        builder.HasKey(key => new { key.UserId, key.Key });
        builder.Property(key => key.UserId).HasColumnName("user_id");
        builder.Property(key => key.Key).HasColumnName("key");
        builder.Property(key => key.RequestFingerprint).HasColumnName("request_fingerprint");
        builder.Property(key => key.OrderId).HasColumnName("order_id");
        builder.Property(key => key.CreatedAt).HasColumnName("created_at");
    }
}
