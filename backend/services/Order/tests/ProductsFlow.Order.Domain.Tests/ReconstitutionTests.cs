using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain;
using ProductsFlow.Order.Domain.Aggregates;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: Reconstitution.
/// </summary>
public class ReconstitutionTests
{
    /// <summary>
    /// Проверяет продолжение саги восстановленного заказа без повторных событий.
    /// </summary>
    [Fact]
    public void RestoredOrderCanResumeSagaWithoutReplayingOldEvents()
    {
        var product = Guid.NewGuid();
        var authorization = Guid.NewGuid();
        var order = Aggregates.Order.Create(Guid.NewGuid(), Guid.NewGuid(),
            [OrderLine.Create(Guid.NewGuid(), product, 2, 100).Value],
            DateTimeOffset.UnixEpoch).Value;
        order.ApplyReservationResult(new HashSet<Guid> { product });
        order.ApplyAuthorizationResult(AuthorizationOutcome.Authorized, authorization);
        var restored = Aggregates.Order.Reconstitute(order.Snapshot());
        Assert.Equal(DateTimeOffset.UnixEpoch, restored.CreatedAt);
        Assert.Equal(SagaStep.AwaitingAllocation, restored.Step);
        Assert.True(restored.ApplyAllocationResult());
        Assert.True(restored.ApplyCaptureResult(authorization, Guid.NewGuid()));
        Assert.Single(restored.Events);
        var completed = Aggregates.Order.Reconstitute(restored.Snapshot());
        Assert.Equal(OrderStatus.Completed, completed.Status);
        Assert.Empty(completed.Events);
        Assert.False(completed.ApplyCaptureResult(authorization, Guid.NewGuid()));
    }

    /// <summary>
    /// Проверяет сохранение блокировок и независимость снимка корзины от последующих изменений.
    /// </summary>
    [Fact]
    public void CartSnapshotPreservesCheckoutLockAndIsIndependentOfLaterChanges()
    {
        var cart = Cart.Create(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UnixEpoch).Value;
        var line = _ = cart.AddLine(Guid.NewGuid(), Guid.NewGuid(), 2, DateTimeOffset.UnixEpoch).Value;
        var orderId = Guid.NewGuid();
        cart.LockForCheckout(orderId);
        var state = cart.Snapshot();
        cart.UnlockAll(orderId);
        cart.UpdateLineQuantity(line.Id, 8);
        var restored = Cart.Reconstitute(state);
        Assert.Equal(orderId, Assert.Single(restored.Lines).LockedByOrderId);
        Assert.Equal(2, restored.Lines[0].Quantity);
        Assert.Equal("line_locked", restored.RemoveLine(line.Id).Error.Code);
    }
}
