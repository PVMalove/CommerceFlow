using ProductsFlow.Inventory.Domain.Enums;
using ProductsFlow.Inventory.Domain.ValueObjects;

namespace ProductsFlow.Inventory.Domain.Tests;

/// <summary>
/// Проверки Value Objects (<c>readonly record struct</c>) и Smart Enum <see cref="InventoryEventType"/>.
/// </summary>
public sealed class InventoryValueObjectsAndSmartEnumTests
{
    /// <summary>
    /// Проверяет валидацию всех 7 Value Objects домена Inventory.
    /// </summary>
    [Fact]
    public void ValueObjectsEnforceDomainInvariants()
    {
        Assert.Equal("invalid_product_id", ProductId.Create(Guid.Empty).Error.Code);
        Assert.Equal("invalid_order_id", OrderId.Create(Guid.Empty).Error.Code);
        Assert.Equal("invalid_reservation_line", ReservationLineId.Create(Guid.Empty).Error.Code);
        Assert.Equal("invalid_stock_quantity", StockQuantity.Create(-1).Error.Code);
        Assert.Equal(0, StockQuantity.Zero.Value);

        Assert.Equal("invalid_quantity", PositiveQuantity.Create(0).Error.Code);
        Assert.Equal("invalid_quantity", PositiveQuantity.Create(PositiveQuantity.MaxAllowed + 1).Error.Code);
        Assert.Equal(42, PositiveQuantity.Create(42).Value.Value);

        Assert.Equal("invalid_adjustment_reason", AdjustmentReason.Create("   ").Error.Code);
        Assert.Equal("invalid_adjustment_reason", AdjustmentReason.Create(new string('x', 201)).Error.Code);
        Assert.Equal("delivery", AdjustmentReason.Create("  delivery  ").Value.Value);

        Assert.Equal("invalid_reservation_ttl", ReservationTtl.Create(0).Error.Code);
        Assert.Equal("invalid_reservation_ttl", ReservationTtl.Create(1441).Error.Code);
        Assert.Equal(TimeSpan.FromMinutes(15), ReservationTtl.Create(15).Value.ToTimeSpan());
    }

    /// <summary>
    /// Проверяет O(1) поиск Smart Enum <see cref="InventoryEventType"/> и привязку к Kafka-топику.
    /// </summary>
    [Fact]
    public void InventoryEventTypeResolvesCanonicalEventsAndKafkaTopic()
    {
        Assert.True(InventoryEventType.TryFromName("inventory.adjusted.v1", out var adjusted));
        Assert.Same(InventoryEventType.StockAdjusted, adjusted);
        Assert.Equal("Inventory", adjusted!.AggregateType);
        Assert.Equal("productsflow.inventory.events.v1", adjusted.Topic);

        Assert.True(InventoryEventType.TryFromName("inventory.reserved.v1", out var reserved));
        Assert.Same(InventoryEventType.ReservationCreated, reserved);
        Assert.False(InventoryEventType.TryFromName("inventory.unknown.v1", out _));
    }
}
