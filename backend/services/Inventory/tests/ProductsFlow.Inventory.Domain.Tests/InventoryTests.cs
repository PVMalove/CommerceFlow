using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Inventory.Domain.Enums;
using ProductsFlow.Inventory.Domain.ValueObjects;

namespace ProductsFlow.Inventory.Domain.Tests;

/// <summary>
/// Проверки доменных правил и контрактов агрегата <see cref="Aggregates.Inventory"/>.
/// </summary>
public sealed class InventoryTests
{
    private static readonly DateTimeOffset FixedUtcNow = DateTimeOffset.Parse("2026-03-15T12:00:00Z");

    /// <summary>
    /// Проверяет защиту резерва от корректировки остатка, явную метку времени события и отсутствие события при отказе.
    /// </summary>
    [Fact]
    public void AdjustmentCannotConsumeReservedStockAndFailedAdjustmentEmitsNoEvent()
    {
        var stock = Aggregates.Inventory.CreateZero(ProductId.NewId());
        Assert.True(stock.Adjust(10, FixedUtcNow).IsSuccess);
        Assert.True(stock.Reserve(6).IsSuccess);
        Assert.Equal(4, stock.Available);
        Assert.Equal("negative_stock_adjustment", stock.Adjust(-5, FixedUtcNow).Error.Code);
        Assert.Equal(10, stock.Quantity);
        Assert.Single(stock.Events);

        var secondAt = FixedUtcNow.AddMinutes(5);
        Assert.True(stock.Adjust(-4, secondAt).IsSuccess);
        Assert.Equal(0, stock.Available);
        Assert.Equal(6, stock.Events[1].QuantityAfter);
        Assert.Equal(secondAt, stock.Events[1].OccurredOnUtc);
        Assert.Equal(InventoryEventType.StockAdjusted.Name, stock.Events[1].EventType);
        Assert.Equal(InventoryEventType.DefaultInventoryEventsTopic, stock.Events[1].Topic);
        Assert.Equal(stock.ProductId.ToString("D"), stock.Events[1].PartitionKey);
    }

    /// <summary>
    /// Проверяет возврат доменной ошибки <c>quantity_overflow</c> вместо выброса <see cref="OverflowException"/>.
    /// </summary>
    [Fact]
    public void AdjustmentDetectsIntegerOverflowAsDomainFailure()
    {
        var stock = Aggregates.Inventory.Reconstitute(new(Guid.NewGuid(), int.MaxValue - 2, 0));
        var overflow = stock.Adjust(10, FixedUtcNow);
        Assert.True(overflow.IsFailure);
        Assert.Equal("quantity_overflow", overflow.Error.Code);
        Assert.Equal(int.MaxValue - 2, stock.Quantity);
        Assert.Empty(stock.Events);
    }

    /// <summary>
    /// Проверяет неизменность остатка при недопустимом резервировании и освобождении.
    /// </summary>
    [Fact]
    public void ReserveAndReleaseRejectInvalidAmountsWithoutMutation()
    {
        var stock = Aggregates.Inventory.CreateZero(Guid.NewGuid());
        Assert.True(stock.Adjust(5, FixedUtcNow).IsSuccess);
        Assert.Equal("invalid_quantity", stock.Reserve(-1).Error.Code);
        Assert.Equal("insufficient_available_stock", stock.Reserve(6).Error.Code);
        Assert.True(stock.Reserve(PositiveQuantity.Create(3).Value).IsSuccess);
        var beforeInvalidQuantity = stock.Snapshot();
        Assert.Equal("invalid_quantity", stock.Reserve(default(PositiveQuantity)).Error.Code);
        Assert.Equal("invalid_quantity", stock.Release(default(PositiveQuantity)).Error.Code);
        Assert.Equal(beforeInvalidQuantity, stock.Snapshot());
        Assert.Equal("invalid_quantity", stock.Release(0).Error.Code);
        Assert.Equal("insufficient_available_stock", stock.Release(4).Error.Code);
        Assert.True(stock.Release(PositiveQuantity.Create(2).Value).IsSuccess);
        Assert.Equal(1, stock.Reserved);
        Assert.Equal(4, stock.Available);
    }

    /// <summary>
    /// Проверяет восстановление без повторных событий, равенство по <see cref="ProductId"/> и отказ при нарушении инварианта.
    /// </summary>
    [Fact]
    public void ReconstitutionDoesNotReplayEventsAndRejectsInvalidState()
    {
        var id = Guid.NewGuid();
        var stock = Aggregates.Inventory.Reconstitute(new(id, 8, 3));
        var sameStock = Aggregates.Inventory.Reconstitute(new(id, 12, 1));
        Assert.Equal(stock, sameStock);
        Assert.Equal(5, stock.Available);
        Assert.Empty(stock.Events);
        Assert.Throws<ArgumentException>(() => Aggregates.Inventory.Reconstitute(new(Guid.NewGuid(), 2, 3)));
        Assert.Throws<ArgumentException>(() => Aggregates.Inventory.CreateZero(Guid.Empty));
        Assert.Throws<ArgumentException>(() => Aggregates.Inventory.CreateZero(default(ProductId)));
    }
}
