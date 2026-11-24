using ProductsFlow.Inventory.Domain.Entities;
using ProductsFlow.Inventory.Domain;
using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Inventory.Domain.ValueObjects;

namespace ProductsFlow.Inventory.Domain.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: Reservation.
/// </summary>
public class ReservationTests
{
    /// <summary>
    /// Проверяет освобождение выделенного резерва и запрет повторного выделения.
    /// </summary>
    [Fact]
    public void AllocatedReservationCanBeReleasedButNotAllocatedTwice()
    {
        var now = DateTimeOffset.UnixEpoch;
        var reservation = Reservation.Create(Guid.NewGuid(),
        [
            ReservationLine.Create(Guid.NewGuid(), Guid.NewGuid(), 2, ReservationLineStatus.Confirmed).Value,
            ReservationLine.Create(Guid.NewGuid(), Guid.NewGuid(), 1, ReservationLineStatus.Unavailable).Value
        ], 15, now);
        Assert.Equal(now.AddMinutes(15), reservation.ExpiresAt);
        Assert.Single(reservation.Events[0].ConfirmedLines);
        Assert.Single(reservation.Events[0].UnavailableLines);
        Assert.True(reservation.Allocate().IsSuccess);
        Assert.Equal("reservation_not_active", reservation.Allocate().Error.Code);
        Assert.True(reservation.Release(ReservationReleaseReason.Manual).IsSuccess);
        Assert.Equal("reservation_not_active", reservation.Release(ReservationReleaseReason.Manual).Error.Code);
        Assert.Equal(3, reservation.Events.Count);
        Assert.Empty(Reservation.Reconstitute(reservation.Snapshot()).Events);
    }
}
