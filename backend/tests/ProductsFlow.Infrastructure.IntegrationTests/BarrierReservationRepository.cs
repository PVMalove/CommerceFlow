using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Inventory.Domain.Repositories;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Сохраняет настоящее EF-хранение и синхронизирует только начальное чтение отсутствующей записи.
/// </summary>
internal sealed class BarrierReservationRepository : IReservationRepository
{
    private readonly IReservationRepository inner;
    private readonly ReservationReadBarrier barrier;

    internal BarrierReservationRepository(IReservationRepository inner, ReservationReadBarrier barrier)
    {
        this.inner = inner;
        this.barrier = barrier;
    }

    /// <inheritdoc />
    public async Task<Reservation?> GetByOrderIdAsync(Guid orderId, CancellationToken ct = default)
    {
        var reservation = await this.inner.GetByOrderIdAsync(orderId, ct);

        if (reservation is null)
        {
            await this.barrier.WaitAsync(ct);
        }

        return reservation;
    }

    /// <inheritdoc />
    public async Task<bool> TryCreateAsync(Reservation reservation, CancellationToken ct = default)
    {
        return await this.inner.TryCreateAsync(reservation, ct);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Reservation>> ClaimExpiredAsync(DateTimeOffset now, int limit, CancellationToken ct = default)
    {
        return await this.inner.ClaimExpiredAsync(now, limit, ct);
    }

    /// <inheritdoc />
    public async Task SaveAsync(Reservation reservation, CancellationToken ct = default)
    {
        await this.inner.SaveAsync(reservation, ct);
    }
}
