using ProductsFlow.Inventory.Domain.Repositories;
using ProductsFlow.Inventory.Domain.UnitOfWork;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Предоставляет обработчику настоящие остатки и синхронизированный репозиторий резерва той же транзакции.
/// </summary>
internal sealed class BarrierInventoryUnitOfWork : IInventoryUnitOfWork
{
    private readonly IInventoryUnitOfWork inner;

    internal BarrierInventoryUnitOfWork(IInventoryUnitOfWork inner, ReservationReadBarrier barrier)
    {
        this.inner = inner;
        Inventory = inner.Inventory;
        Reservations = new BarrierReservationRepository(inner.Reservations, barrier);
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
    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        await this.inner.CommitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        await this.inner.RollbackAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await this.inner.DisposeAsync();
    }
}
