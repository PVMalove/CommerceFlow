using ProductsFlow.Inventory.Domain.Repositories;
using ProductsFlow.Kernel.Domain.Abstractions;

namespace ProductsFlow.Inventory.Domain.UnitOfWork;

/// <summary>
/// Граница атомарного сохранения репозиториев сервиса; освобождение без фиксации отменяет изменения.
/// </summary>
public interface IInventoryUnitOfWork : IUnitOfWork
{
    /// <summary>
    /// Репозиторий остатков в текущей транзакции.
    /// </summary>
    IInventoryRepository Inventory
    {
        get;
    }

    /// <summary>
    /// Репозиторий резервов в той же физической транзакции, что и остатки.
    /// </summary>
    IReservationRepository Reservations
    {
        get;
    }
}
