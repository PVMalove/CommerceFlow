using ProductsFlow.Order.Domain.Aggregates;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Tests;

/// <summary>
/// Проверки state-based снимков и восстановления агрегатов <see cref="Aggregates.Order"/> и <see cref="Cart"/>.
/// </summary>
public sealed class ReconstitutionTests
{
    private static readonly DateTimeOffset CreatedAt = DateTimeOffset.UnixEpoch;
    private static readonly DateTimeOffset CapturedAt = DateTimeOffset.Parse("2026-01-01T00:05:00Z");

    /// <summary>
    /// Проверяет продолжение саги восстановленного заказа без повторных событий.
    /// </summary>
    [Fact]
    public void RestoredOrderCanResumeSagaWithoutReplayingOldEvents()
    {
        var product = ProductId.Create(Guid.NewGuid()).Value;
        var authorization = PaymentAuthorizationId.Create(Guid.NewGuid()).Value;
        var order = Aggregates.Order.Create(
            OrderId.NewId(),
            CustomerId.Create(Guid.NewGuid()).Value,
            [OrderLine.CreateFromKopecks(Guid.NewGuid(), product.Value, 2, 100).Value],
            CreatedAt).Value;

        order.ApplyReservationResult(new HashSet<ProductId> { product });
        order.ApplyAuthorizationResult(AuthorizationOutcome.Authorized, authorization);

        var restored = Aggregates.Order.Reconstitute(order.Snapshot());
        Assert.Equal(CreatedAt, restored.CreatedAtUtc);
        Assert.Equal(SagaStep.AwaitingAllocation, restored.Step);
        Assert.True(restored.ApplyAllocationResult());
        Assert.True(restored.ApplyCaptureResult(authorization, Guid.NewGuid(), CapturedAt));
        Assert.Single(restored.Events);

        var completed = Aggregates.Order.Reconstitute(restored.Snapshot());
        Assert.Equal(OrderStatus.Completed, completed.Status);
        Assert.Empty(completed.Events);
        Assert.False(completed.ApplyCaptureResult(authorization, Guid.NewGuid(), CapturedAt));
    }

    /// <summary>
    /// Проверяет сохранение блокировок и независимость снимка корзины от последующих изменений.
    /// </summary>
    [Fact]
    public void CartSnapshotPreservesCheckoutLockAndIsIndependentOfLaterChanges()
    {
        var cart = Cart.Create(CartId.NewId(), CustomerId.Create(Guid.NewGuid()).Value, CreatedAt).Value;
        var line = cart.AddLine(CartLineId.NewId(), ProductId.Create(Guid.NewGuid()).Value,
            LineQuantity.Create(2).Value, CreatedAt).Value;
        var orderId = OrderId.NewId();
        Assert.True(cart.LockForCheckout(orderId).IsSuccess);

        var state = cart.Snapshot();
        cart.UnlockAll(orderId);
        Assert.True(cart.UpdateLineQuantity(line.Id, LineQuantity.Create(8).Value).IsSuccess);

        var restored = Cart.Reconstitute(state);
        Assert.Equal(orderId, Assert.Single(restored.Lines).LockedByOrderId);
        Assert.Equal(2, restored.Lines[0].Quantity.Value);
        Assert.Equal("line_locked", restored.RemoveLine(line.Id).Error.Code);
    }
}
