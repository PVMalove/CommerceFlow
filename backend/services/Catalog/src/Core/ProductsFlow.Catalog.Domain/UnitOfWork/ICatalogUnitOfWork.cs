using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Kernel.Domain.Abstractions;

namespace ProductsFlow.Catalog.Domain.UnitOfWork;

/// <summary>
/// Граница атомарного сохранения репозиториев сервиса; освобождение без фиксации отменяет изменения.
/// </summary>
public interface ICatalogUnitOfWork : IUnitOfWork
{
    /// <summary>
    /// Репозиторий товаров в текущей транзакции.
    /// </summary>
    IProductRepository Products
    {
        get;
    }

    /// <summary>
    /// Проекция владельцев в той же транзакции.
    /// </summary>
    IOwnerReadModel Owners
    {
        get;
    }

    /// <summary>
    /// История изменений товаров в текущей транзакции.
    /// </summary>
    IProductAuditReader Audit
    {
        get;
    }

    /// <summary>Добавляет событие в outbox текущей транзакции.</summary>
    Task AppendOutboxAsync(IDomainEvent message, CancellationToken cancellationToken = default);

    /// <summary>
    /// Inbox пользовательских событий Identity в текущей транзакции.
    /// </summary>
    IProcessedIdentityEventRepository IdentityEvents
    {
        get;
    }
}
