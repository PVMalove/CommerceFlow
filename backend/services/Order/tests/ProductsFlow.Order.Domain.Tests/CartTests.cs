using ProductsFlow.Order.Domain.Aggregates;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Tests;

/// <summary>
/// Проверки инвариантов серверной корзины <see cref="Cart"/>, блокировок checkout и компенсации.
/// </summary>
public sealed class CartTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
    private static Cart NewCart() => Cart.Create(CartId.NewId(), CustomerId.Create(Guid.NewGuid()).Value, Now).Value;

    /// <summary>
    /// Проверяет объединение одного товара и отсутствие мутаций при недопустимом количестве или времени.
    /// </summary>
    [Fact]
    public void AddingSameProductMergesAndInvalidQuantitiesDoNotMutateCart()
    {
        var cart = NewCart();
        var product = ProductId.Create(Guid.NewGuid()).Value;
        var line = cart.AddLine(CartLineId.NewId(), product, LineQuantity.Create(2).Value, Now).Value;
        Assert.Same(line, cart.AddLine(CartLineId.NewId(), product, LineQuantity.Create(3).Value, Now).Value);
        Assert.Equal(5, line.Quantity.Value);
        Assert.Equal("invalid_quantity", cart.AddLine(CartLineId.NewId(), product, default, Now).Error.Code);
        Assert.Equal("invalid_timestamp",
            cart.AddLine(CartLineId.NewId(), product, LineQuantity.Create(1).Value, default).Error.Code);
        Assert.Equal("invalid_quantity", cart.UpdateLineQuantity(line.Id, default).Error.Code);
        Assert.Equal(5, Assert.Single(cart.Lines).Quantity.Value);
    }

    /// <summary>
    /// Проверяет блокировку корзины и возврат недоступных товаров после частичного резерва.
    /// </summary>
    [Fact]
    public void CheckoutLocksLinesAndPartialReservationLeavesUnavailableItems()
    {
        var cart = NewCart();
        var confirmed = cart.AddLine(CartLineId.NewId(), ProductId.Create(Guid.NewGuid()).Value,
            LineQuantity.Create(1).Value, Now).Value;
        var unavailable = cart.AddLine(CartLineId.NewId(), ProductId.Create(Guid.NewGuid()).Value,
            LineQuantity.Create(2).Value, Now).Value;
        var orderId = OrderId.NewId();
        Assert.True(cart.LockForCheckout(orderId).IsSuccess);
        Assert.Equal("line_locked", cart.RemoveLine(confirmed.Id).Error.Code);
        Assert.Equal("line_locked",
            cart.AddLine(CartLineId.NewId(), unavailable.ProductId, LineQuantity.Create(1).Value, Now).Error.Code);
        Assert.Equal("checkout_already_in_progress", cart.LockForCheckout(OrderId.NewId()).Error.Code);
        cart.ResolvePartialReservation(orderId, new HashSet<ProductId> { confirmed.ProductId });
        Assert.Same(unavailable, Assert.Single(cart.Lines));
        Assert.Null(unavailable.LockedByOrderId);
        Assert.Equal(Cart.InsufficientStock, unavailable.UnavailableReason);
        Assert.False(cart.HasLockedLines);
    }

    /// <summary>
    /// Проверяет ограничение разблокировки и разрешения резерва строками указанного заказа.
    /// </summary>
    [Fact]
    public void UnlockAndResolutionOnlyAffectLinesOwnedByTheOrder()
    {
        var cart = NewCart();
        var line = cart.AddLine(CartLineId.NewId(), ProductId.Create(Guid.NewGuid()).Value,
            LineQuantity.Create(1).Value, Now).Value;
        var owner = OrderId.NewId();
        Assert.True(cart.LockForCheckout(owner).IsSuccess);
        cart.UnlockAll(OrderId.NewId());
        cart.ResolvePartialReservation(OrderId.NewId(), new HashSet<ProductId> { line.ProductId });
        Assert.Equal(owner, Assert.Single(cart.Lines).LockedByOrderId);
        cart.UnlockAll(owner);
        Assert.Null(line.LockedByOrderId);
    }

    /// <summary>
    /// Проверяет объединение свободных строк при компенсации без изменения заблокированных и защиту от переполнения.
    /// </summary>
    [Fact]
    public void CompensationMergesFreeLinesAndPreservesLockedLines()
    {
        var cart = NewCart();
        var locked = cart.AddLine(CartLineId.NewId(), ProductId.Create(Guid.NewGuid()).Value,
            LineQuantity.Create(3).Value, Now).Value;
        Assert.True(cart.LockForCheckout(OrderId.NewId()).IsSuccess);
        var free = cart.AddLine(CartLineId.NewId(), ProductId.Create(Guid.NewGuid()).Value,
            LineQuantity.Create(1).Value, Now).Value;
        var returnedProduct = ProductId.Create(Guid.NewGuid()).Value;

        var returned = cart.ReturnOrderLines(
        [
            OrderLine.CreateFromKopecks(Guid.NewGuid(), locked.ProductId.Value, 5, 100).Value,
            OrderLine.CreateFromKopecks(Guid.NewGuid(), free.ProductId.Value, 2, 100).Value,
            OrderLine.CreateFromKopecks(Guid.NewGuid(), returnedProduct.Value, 4, 100).Value
        ], OrderFailureReason.PaymentDeclined.Name, Now);

        Assert.True(returned.IsSuccess);
        Assert.Equal(3, locked.Quantity.Value);
        Assert.Null(locked.UnavailableReason);
        Assert.Equal(3, free.Quantity.Value);
        Assert.Equal(OrderFailureReason.PaymentDeclined.Name, free.UnavailableReason);
        Assert.Equal(4, cart.Lines.Single(line => line.ProductId == returnedProduct).Quantity.Value);

        var invalidTimestamp = cart.ReturnOrderLines([], OrderFailureReason.PaymentDeclined.Name, default);
        Assert.Equal("invalid_timestamp", invalidTimestamp.Error.Code);

        var overflow = cart.ReturnOrderLines(
        [
            OrderLine.CreateFromKopecks(Guid.NewGuid(), free.ProductId.Value, int.MaxValue, 100).Value
        ], OrderFailureReason.PaymentDeclined.Name, Now);
        Assert.Equal("quantity_overflow", overflow.Error.Code);
        Assert.Equal(3, free.Quantity.Value);
    }
}
