using ProductsFlow.Kernel.Domain.Abstractions;
using ProductsFlow.Order.Domain.Repositories;

namespace ProductsFlow.Order.Domain.UnitOfWork;

/// <summary>
/// Граница атомарного сохранения репозиториев сервиса; освобождение без фиксации отменяет изменения.
/// </summary>
public interface ICartUnitOfWork : IUnitOfWork
{
    /// <summary>
    /// Репозиторий корзин в текущей транзакции.
    /// </summary>
    ICartRepository Carts
    {
        get;
    }
}
