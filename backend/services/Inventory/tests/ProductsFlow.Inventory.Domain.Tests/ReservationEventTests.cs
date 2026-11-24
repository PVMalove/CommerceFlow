using ProductsFlow.Inventory.Domain.Entities;
using ProductsFlow.Inventory.Domain;
using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Inventory.Domain.ValueObjects;

namespace ProductsFlow.Inventory.Domain.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: ReservationEvent.
/// </summary>
public class ReservationEventTests
{
    /// <summary>
    /// Проверяет разделение подтверждённых и недоступных позиций в событии резерва.
    /// </summary>
    [Fact]
    public void ReservedPayloadSeparatesConfirmedAndUnavailableQuantities()
    {
        var product = Guid.NewGuid();
        var reservation = Reservation.Create(Guid.NewGuid(),
            [ReservationLine.Create(Guid.NewGuid(), product, 3, ReservationLineStatus.Unavailable).Value], 15,
            DateTimeOffset.UnixEpoch);
        var item = Assert.IsType<Dictionary<string, object?>>(Assert.Single(
            Assert.IsType<object[]>(Assert.Single(reservation.PullEvents()).ToPayload()["unavailable_lines"])));
        Assert.Equal(product.ToString(), item["product_id"]);
        Assert.Equal(3, item["requested_quantity"]);
        Assert.Empty(reservation.PullEvents());
    }
}
