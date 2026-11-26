using Microsoft.EntityFrameworkCore.Storage;
using ProductsFlow.Inventory.Domain.Repositories;
using ProductsFlow.Inventory.Domain.UnitOfWork;

namespace ProductsFlow.Inventory.Infrastructure.Transactions;

/// <summary>
/// Объединяет scoped-репозитории и транзакцию; при внешнем владельце допускает только выполнение и освобождение области.
/// </summary>
public sealed class PostgresInventoryUnitOfWork : IInventoryUnitOfWork
{
    private readonly IAsyncDisposable scope;
    private readonly IDbContextTransaction transaction;
    private readonly bool ownsTransaction;

    /// <summary>
    /// Принимает уже созданные контейнером репозитории общей транзакции.
    /// </summary>
    /// <param name="scope">Область зависимостей, освобождаемая вместе с unit of work.</param>
    /// <param name="transaction">Транзакция общего контекста Inventory.</param>
    /// <param name="inventory">Репозиторий остатков.</param>
    /// <param name="reservations">Репозиторий резервов.</param>
    /// <param name="ownsTransaction">Разрешает commit и rollback при <c>true</c>; внешнюю транзакцию завершает её владелец.</param>
    public PostgresInventoryUnitOfWork(
        IAsyncDisposable scope,
        IDbContextTransaction transaction,
        IInventoryRepository inventory,
        IReservationRepository reservations,
        bool ownsTransaction)
    {
        this.scope = scope;
        this.transaction = transaction;
        this.ownsTransaction = ownsTransaction;
        Inventory = inventory;
        Reservations = reservations;
    }

    /// <inheritdoc />
    public IInventoryRepository Inventory
    {
        get;
    }

    /// <inheritdoc />
    public IReservationRepository Reservations
    {
        get;
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">Транзакция принадлежит внешнему обработчику сообщения.</exception>
    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        EnsureTransactionOwnership();
        await this.transaction.CommitAsync(cancellationToken);
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">Транзакция принадлежит внешнему обработчику сообщения.</exception>
    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        EnsureTransactionOwnership();
        await this.transaction.RollbackAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            await this.transaction.DisposeAsync();
        }
        finally
        {
            await this.scope.DisposeAsync();
        }
    }

    private void EnsureTransactionOwnership()
    {
        if (!this.ownsTransaction)
        {
            throw new InvalidOperationException("The caller owns the Inventory transaction.");
        }
    }
}
