using ProductsFlow.Inventory.Domain.Entities;
using ProductsFlow.Inventory.Domain.ValueObjects;

namespace ProductsFlow.Inventory.Domain.Tests;

/// <summary>
/// Проверки инвариантов строки резерва.
/// </summary>
public class ReservationLineTests
{
    /// <summary>
    /// Проверяет идентификаторы, количество и принадлежность статуса перечислению.
    /// </summary>
    [Fact]
    public void FactoryRejectsInvalidLineAndPreservesValidValues()
    {
        var id = Guid.NewGuid();
        var product = Guid.NewGuid();
        Assert.True(ReservationLine.Create(Guid.Empty, product, 1, ReservationLineStatus.Confirmed).IsFailure);
        Assert.True(ReservationLine.Create(id, Guid.Empty, 1, ReservationLineStatus.Confirmed).IsFailure);
        Assert.True(ReservationLine.Create(id, product, 0, ReservationLineStatus.Confirmed).IsFailure);
        Assert.True(ReservationLine.Create(id, product, -1, ReservationLineStatus.Confirmed).IsFailure);
        Assert.True(ReservationLine.Create(id, product, 1, (ReservationLineStatus)int.MaxValue).IsFailure);
        var line = ReservationLine.Create(id, product, 2, ReservationLineStatus.Unavailable).Value;
        Assert.Equal(id, line.Id);
        Assert.Equal(product, line.ProductId);
        Assert.Equal(2, line.Quantity);
        Assert.Equal(ReservationLineStatus.Unavailable, line.Status);
    }
}
