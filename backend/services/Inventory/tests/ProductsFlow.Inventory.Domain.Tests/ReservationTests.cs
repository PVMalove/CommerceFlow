using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Inventory.Domain.Entities;
using ProductsFlow.Inventory.Domain.Enums;
using ProductsFlow.Inventory.Domain.Services;
using ProductsFlow.Inventory.Domain.ValueObjects;

namespace ProductsFlow.Inventory.Domain.Tests;

/// <summary>
/// Проверки доменных правил, TTL-истечения и политик агрегата <see cref="Reservation"/>.
/// </summary>
public sealed class ReservationTests
{
    /// <summary>
    /// Проверяет защиту фабрик от неинициализированных идентификатора заказа и срока резерва.
    /// </summary>
    [Fact]
    public void CreationRejectsDefaultOrderIdAndTtl()
    {
        var now = DateTimeOffset.Parse("2026-03-15T12:00:00Z");
        var orderId = OrderId.NewId();
        var ttl = ReservationTtl.Create(15).Value;

        Assert.Throws<ArgumentException>("orderId", () => Reservation.Create(default(OrderId), [], ttl, now));
        Assert.Throws<ArgumentException>("ttl", () => Reservation.Create(orderId, [], default(ReservationTtl), now));
        Assert.Throws<ArgumentException>("orderId", () => Reservation.Create(Guid.Empty, [], 15, now));
        Assert.Throws<ArgumentException>("ttlMinutes", () => Reservation.Create(orderId.Value, [], 0, now));
    }

    /// <summary>
    /// Проверяет выделение активного непросроченного резерва, запрет повторного выделения и освобождение с явным временем.
    /// </summary>
    [Fact]
    public void AllocatedReservationCanBeReleasedButNotAllocatedTwice()
    {
        var now = DateTimeOffset.Parse("2026-03-15T12:00:00Z");
        var reservation = Reservation.Create(
            OrderId.NewId(),
            [
                ReservationLine.Create(Guid.NewGuid(), Guid.NewGuid(), 2, ReservationLineStatus.Confirmed).Value,
                ReservationLine.Create(Guid.NewGuid(), Guid.NewGuid(), 1, ReservationLineStatus.Unavailable).Value
            ],
            ReservationTtl.Create(15).Value,
            now);

        Assert.Equal(now.AddMinutes(15), reservation.ExpiresAt);
        Assert.Single(reservation.Events[0].ConfirmedLines);
        Assert.Single(reservation.Events[0].UnavailableLines);
        Assert.Equal(now, reservation.Events[0].OccurredOnUtc);
        Assert.Equal(InventoryEventType.ReservationCreated.Name, reservation.Events[0].EventType);

        var allocateAt = now.AddMinutes(5);
        Assert.True(ReservationLifecyclePolicy.CanAllocate(reservation, allocateAt));
        Assert.True(reservation.Allocate(allocateAt).IsSuccess);
        Assert.Equal("reservation_not_active", reservation.Allocate(allocateAt).Error.Code);

        var releaseAt = now.AddMinutes(6);
        Assert.True(reservation.Release(ReservationReleaseReason.Manual, releaseAt).IsSuccess);
        Assert.Equal("reservation_not_active", reservation.Release(ReservationReleaseReason.Manual, releaseAt).Error.Code);
        Assert.Equal(3, reservation.Events.Count);
        Assert.Equal(releaseAt, reservation.Events[2].OccurredOnUtc);
        Assert.Empty(Reservation.Reconstitute(reservation.Snapshot()).Events);
    }

    /// <summary>
    /// Проверяет отказ выделения просроченного резерва (<c>reservation_expired</c>) и корректность <see cref="ReservationLifecyclePolicy"/>.
    /// </summary>
    [Fact]
    public void ExpiredReservationCannotBeAllocatedAndBuildsDeterministicReleasePlan()
    {
        var now = DateTimeOffset.Parse("2026-03-15T12:00:00Z");
        var productB = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");
        var productA = Guid.Parse("00000000-0000-0000-0000-000000000001");

        var reservation = Reservation.Create(
            Guid.NewGuid(),
            [
                ReservationLine.Create(Guid.NewGuid(), productB, 2, ReservationLineStatus.Confirmed).Value,
                ReservationLine.Create(Guid.NewGuid(), Guid.NewGuid(), 1, ReservationLineStatus.Unavailable).Value,
                ReservationLine.Create(Guid.NewGuid(), productA, 4, ReservationLineStatus.Confirmed).Value
            ],
            15,
            now);

        var expiredAt = now.AddMinutes(15);
        Assert.True(ReservationLifecyclePolicy.ShouldExpire(reservation, expiredAt));
        Assert.False(ReservationLifecyclePolicy.CanAllocate(reservation, expiredAt));

        var allocate = reservation.Allocate(expiredAt);
        Assert.True(allocate.IsFailure);
        Assert.Equal("reservation_expired", allocate.Error.Code);

        var plan = ReservationLifecyclePolicy.BuildOrderedReleasePlan(reservation);
        Assert.Equal(2, plan.Count);
        Assert.Equal(productA, plan[0].ProductId);
        Assert.Equal(productB, plan[1].ProductId);
    }
}
