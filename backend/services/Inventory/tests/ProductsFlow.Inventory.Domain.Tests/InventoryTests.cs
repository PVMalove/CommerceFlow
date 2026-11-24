using ProductsFlow.Inventory.Domain;

namespace ProductsFlow.Inventory.Domain.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: Inventory.
/// </summary>
public class InventoryTests
{
    /// <summary>
    /// Проверяет защиту резерва от корректировки остатка и отсутствие события при отказе.
    /// </summary>
    [Fact]
    public void AdjustmentCannotConsumeReservedStockAndFailedAdjustmentEmitsNoEvent()
    {
        var stock = Aggregates.Inventory.CreateZero(Guid.NewGuid());
        stock.Adjust(10);
        stock.Reserve(6);
        Assert.Equal(4, stock.Available);
        Assert.Equal("negative_stock_adjustment", stock.Adjust(-5).Error.Code);
        Assert.Equal(10, stock.Quantity);
        Assert.Single(stock.Events);
        stock.Adjust(-4);
        Assert.Equal(0, stock.Available);
        Assert.Equal(6, stock.Events[1].QuantityAfter);
    }

    /// <summary>
    /// Проверяет неизменность остатка при недопустимом резервировании и освобождении.
    /// </summary>
    [Fact]
    public void ReserveAndReleaseRejectInvalidAmountsWithoutMutation()
    {
        var stock = Aggregates.Inventory.CreateZero(Guid.NewGuid());
        stock.Adjust(5);
        Assert.Equal("invalid_quantity", stock.Reserve(-1).Error.Code);
        Assert.Equal("insufficient_available_stock", stock.Reserve(6).Error.Code);
        stock.Reserve(3);
        Assert.Equal("invalid_quantity", stock.Release(0).Error.Code);
        Assert.Equal("insufficient_available_stock", stock.Release(4).Error.Code);
        stock.Release(2);
        Assert.Equal(1, stock.Reserved);
        Assert.Equal(4, stock.Available);
    }

    /// <summary>
    /// Проверяет восстановление без повторных событий и отказ при нарушении инварианта остатка.
    /// </summary>
    [Fact]
    public void ReconstitutionDoesNotReplayEventsAndRejectsInvalidState()
    {
        var stock = Aggregates.Inventory.Reconstitute(new(Guid.NewGuid(), 8, 3));
        Assert.Equal(5, stock.Available);
        Assert.Empty(stock.Events);
        Assert.Throws<ArgumentException>(() => Aggregates.Inventory.Reconstitute(new(Guid.NewGuid(), 2, 3)));
    }
}
