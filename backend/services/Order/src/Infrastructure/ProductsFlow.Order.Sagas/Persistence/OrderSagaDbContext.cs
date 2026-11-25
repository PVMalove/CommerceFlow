using MassTransit;
using EFCore.PostgresExtensions.Extensions;
using MassTransit.EntityFrameworkCoreIntegration;
using Microsoft.EntityFrameworkCore;

namespace ProductsFlow.Order.Sagas.Persistence;

/// <summary>
/// Хранит состояние саги, consumer inbox и transactional outbox в одной базе и транзакции.
/// </summary>
/// <param name="options">Параметры контекста или выполнения процесса.</param>
public sealed class OrderSagaDbContext(DbContextOptions<OrderSagaDbContext> options) : SagaDbContext(options)
{
    /// <summary>
    /// Сохранённые экземпляры, включая завершённые саги для обработки поздних ответов.
    /// </summary>
    public DbSet<OrderSagaState> Orders => Set<OrderSagaState>();

    /// <inheritdoc />
    protected override IEnumerable<ISagaClassMap> Configurations
    {
        get
        {
            yield return new OrderSagaMap();
        }
    }

    /// <inheritdoc />
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseQueryLocks();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("order_saga");
        base.OnModelCreating(modelBuilder);
        modelBuilder.AddInboxStateEntity();
        modelBuilder.AddOutboxMessageEntity();
        modelBuilder.AddOutboxStateEntity();
    }
}
