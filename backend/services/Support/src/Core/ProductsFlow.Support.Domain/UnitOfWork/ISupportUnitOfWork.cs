using ProductsFlow.Kernel.Domain.Abstractions;
using ProductsFlow.Support.Domain.Repositories;

namespace ProductsFlow.Support.Domain.UnitOfWork;

/// <summary>
/// Граница атомарного сохранения репозиториев сервиса; освобождение без фиксации отменяет изменения.
/// </summary>
public interface ISupportUnitOfWork : IUnitOfWork
{
    /// <summary>
    /// Репозиторий обращений в текущей транзакции.
    /// </summary>
    ITicketRepository Tickets
    {
        get;
    }
}
