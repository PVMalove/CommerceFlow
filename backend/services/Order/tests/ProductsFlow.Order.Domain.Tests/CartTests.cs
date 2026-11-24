using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain;
using ProductsFlow.Order.Domain.Aggregates;

namespace ProductsFlow.Order.Domain.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: Cart.
/// </summary>
public class CartTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
    private static Cart NewCart() => Cart.Create(Guid.NewGuid(), Guid.NewGuid(), Now).Value;

    /// <summary>
    /// Проверяет объединение одного товара и отсутствие изменений при недопустимом количестве.
    /// </summary>
    [Fact]
    public void AddingSameProductMergesAndInvalidQuantitiesDoNotMutateCart()
    {
        var cart = NewCart();
        var product = Guid.NewGuid();
        var line = cart.AddLine(Guid.NewGuid(), product, 2, Now).Value;
        Assert.Same(line, cart.AddLine(Guid.NewGuid(), product, 3, Now).Value);
        Assert.Equal(5, line.Quantity);
        Assert.Equal("invalid_quantity", cart.AddLine(Guid.NewGuid(), product, 0, Now).Error.Code);
        Assert.Equal("invalid_quantity", cart.UpdateLineQuantity(line.Id, -1).Error.Code);
        Assert.Equal(5, Assert.Single(cart.Lines).Quantity);
    }

    /// <summary>
    /// Проверяет блокировку корзины и возврат недоступных товаров после частичного резерва.
    /// </summary>
    [Fact]
    public void CheckoutLocksLinesAndPartialReservationLeavesUnavailableItems()
    {
        var cart = NewCart();
        var confirmed = cart.AddLine(Guid.NewGuid(), Guid.NewGuid(), 1, Now).Value;
        var unavailable = cart.AddLine(Guid.NewGuid(), Guid.NewGuid(), 2, Now).Value;
        var orderId = Guid.NewGuid();
        cart.LockForCheckout(orderId);
        Assert.Equal("line_locked", cart.RemoveLine(confirmed.Id).Error.Code);
        Assert.Equal("line_locked", cart.AddLine(Guid.NewGuid(), unavailable.ProductId, 1, Now).Error.Code);
        Assert.Equal("checkout_already_in_progress", cart.LockForCheckout(Guid.NewGuid()).Error.Code);
        cart.ResolvePartialReservation(orderId, new HashSet<Guid> { confirmed.ProductId });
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
        var line = cart.AddLine(Guid.NewGuid(), Guid.NewGuid(), 1, Now).Value;
        var owner = Guid.NewGuid();
        cart.LockForCheckout(owner);
        cart.UnlockAll(Guid.NewGuid());
        cart.ResolvePartialReservation(Guid.NewGuid(), new HashSet<Guid> { line.ProductId });
        Assert.Equal(owner, Assert.Single(cart.Lines).LockedByOrderId);
        cart.UnlockAll(owner);
        Assert.Null(line.LockedByOrderId);
    }

    /// <summary>
    /// Проверяет объединение свободных строк при компенсации без изменения заблокированных.
    /// </summary>
    [Fact]
    public void CompensationMergesFreeLinesAndPreservesLockedLines()
    {
        var cart = NewCart();
        var locked = cart.AddLine(Guid.NewGuid(), Guid.NewGuid(), 3, Now).Value;
        cart.LockForCheckout(Guid.NewGuid());
        var free = cart.AddLine(Guid.NewGuid(), Guid.NewGuid(), 1, Now).Value;
        var returnedProduct = Guid.NewGuid();
        cart.ReturnOrderLines(
        [
            OrderLine.Create(Guid.NewGuid(), locked.ProductId, 5, 100).Value,
            OrderLine.Create(Guid.NewGuid(), free.ProductId, 2, 100).Value,
            OrderLine.Create(Guid.NewGuid(), returnedProduct, 4, 100).Value
        ], "PAYMENT_DECLINED", Now);
        Assert.Equal(3, locked.Quantity);
        Assert.Null(locked.UnavailableReason);
        Assert.Equal(3, free.Quantity);
        Assert.Equal("PAYMENT_DECLINED", free.UnavailableReason);
        Assert.Equal(4, cart.Lines.Single(line => line.ProductId == returnedProduct).Quantity);
    }
}
