using Microsoft.EntityFrameworkCore.Storage;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.UnitOfWork;

namespace ProductsFlow.Catalog.Infrastructure.Transactions;

/// <summary>
/// Граница атомарного сохранения репозиториев переходного PostgreSQL-адаптера;
/// освобождение без фиксации отменяет изменения и возвращает пулируемый <c>CatalogDbContext</c> в пул.
/// </summary>
public sealed class PostgresCatalogUnitOfWork : ICatalogUnitOfWork
{
    private readonly IAsyncDisposable owner;
    private readonly IDbContextTransaction transaction;
    private bool completed;

    /// <summary>
    /// Связывает владеющий ресурс (пулируемый контекст или DI-область), транзакцию и её репозитории.
    /// </summary>
    /// <param name="owner">Владеющий ресурс, освобождаемый вместе с транзакцией.</param>
    /// <param name="transaction">Открытая транзакция контекста Catalog.</param>
    /// <param name="products">Репозиторий товаров в этой транзакции.</param>
    /// <param name="owners">Проекция владельцев в этой транзакции.</param>
    /// <param name="audit">Чтение истории изменений в этой транзакции.</param>
    /// <param name="identityEvents">Inbox пользовательских событий в этой транзакции.</param>
    public PostgresCatalogUnitOfWork(
        IAsyncDisposable owner,
        IDbContextTransaction transaction,
        IProductRepository products,
        IOwnerReadModel owners,
        IProductAuditReader audit,
        IProcessedIdentityEventRepository identityEvents)
    {
        this.owner = owner;
        this.transaction = transaction;
        Products = products;
        Owners = owners;
        Audit = audit;
        IdentityEvents = identityEvents;
    }

    /// <summary>
    /// Репозиторий товаров в текущей транзакции.
    /// </summary>
    public IProductRepository Products { get; }

    /// <summary>
    /// Проекция владельцев в текущей транзакции.
    /// </summary>
    public IOwnerReadModel Owners { get; }

    /// <summary>
    /// История изменений товаров в текущей транзакции.
    /// </summary>
    public IProductAuditReader Audit { get; }

    /// <summary>
    /// Inbox пользовательских событий в текущей транзакции.
    /// </summary>
    public IProcessedIdentityEventRepository IdentityEvents { get; }

    /// <summary>
    /// Фиксирует изменения текущей транзакции.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после фиксации транзакции.</returns>
    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        await transaction.CommitAsync(cancellationToken);
        this.completed = true;
    }

    /// <summary>
    /// Отменяет изменения текущей транзакции, если она ещё не была завершена.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после отката транзакции.</returns>
    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        if (this.completed)
        {
            return;
        }

        await transaction.RollbackAsync(cancellationToken);
        this.completed = true;
    }

    /// <summary>
    /// Освобождает транзакцию и возвращает пулируемый контекст обратно в пул EF Core.
    /// </summary>
    /// <returns>Задача <see cref="ValueTask"/>, которая завершается после освобождения ресурсов.</returns>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await transaction.DisposeAsync();
        }
        finally
        {
            await owner.DisposeAsync();
        }
    }
}
