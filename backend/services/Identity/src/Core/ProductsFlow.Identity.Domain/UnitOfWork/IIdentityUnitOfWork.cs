using ProductsFlow.Identity.Domain.Repositories;
using ProductsFlow.Kernel.Domain.Abstractions;

namespace ProductsFlow.Identity.Domain.UnitOfWork;

/// <summary>
/// Граница атомарного сохранения репозиториев сервиса; освобождение без фиксации отменяет изменения.
/// </summary>
public interface IIdentityUnitOfWork : IUnitOfWork
{
    /// <summary>
    /// Репозиторий пользователей в текущей транзакции.
    /// </summary>
    IUserRepository Users
    {
        get;
    }
}
