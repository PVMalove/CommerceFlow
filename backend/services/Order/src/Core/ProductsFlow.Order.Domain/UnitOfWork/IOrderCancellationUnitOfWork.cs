using ProductsFlow.Kernel.Domain.Abstractions;
using ProductsFlow.Order.Domain.Repositories;

namespace ProductsFlow.Order.Domain.UnitOfWork;

/// <summary>
/// Граница атомарного сохранения репозиториев сервиса; освобождение без фиксации отменяет изменения.
/// </summary>
public interface IOrderCancellationUnitOfWork : IUnitOfWork
{
    /// <summary>
    /// Репозиторий заказов в текущей транзакции.
    /// </summary>
    IOrderRepository Orders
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
