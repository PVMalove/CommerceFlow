using ProductsFlow.Kernel.Domain.Abstractions;
using ProductsFlow.Payment.Domain.Repositories;

namespace ProductsFlow.Payment.Domain.UnitOfWork;

/// <summary>
/// Граница атомарного сохранения репозиториев сервиса; освобождение без фиксации отменяет изменения.
/// </summary>
public interface IPaymentUnitOfWork : IUnitOfWork
{
    /// <summary>
    /// Репозиторий авторизаций в текущей транзакции.
    /// </summary>
    IPaymentAuthorizationRepository Payments
    {
        get;
    }
}
