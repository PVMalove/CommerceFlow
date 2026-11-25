using ProductsFlow.Order.Domain.Repositories;

namespace ProductsFlow.Order.Domain.UnitOfWork;

/// <summary>
/// Граница атомарного сохранения репозиториев сервиса; освобождение без фиксации отменяет изменения.
/// </summary>
public interface ICheckoutUnitOfWork : ICartUnitOfWork
{
    /// <summary>
    /// Репозиторий заказов в текущей транзакции.
    /// </summary>
    IOrderRepository Orders
    {
        get;
    }

    /// <summary>
    /// Записи ключей оформления в текущей транзакции.
    /// </summary>
    IIdempotencyKeyRepository IdempotencyKeys
    {
        get;
    }

    /// <summary>
    /// Очередь исходящих команд саги в текущей транзакции.
    /// </summary>
    ISagaCommandOutboxRepository SagaCommandOutbox
    {
        get;
    }
}
