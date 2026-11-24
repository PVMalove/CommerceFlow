using System.Text.Json;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: Order.
/// </summary>
public class OrderTests
{
    private readonly Guid product1 = Guid.NewGuid();
    private readonly Guid product2 = Guid.NewGuid();

    private Aggregates.Order CreateOrder() => Aggregates.Order.Create(Guid.NewGuid(), Guid.NewGuid(),
    [
        OrderLine.Create(Guid.NewGuid(), this.product1, 2, 150).Value,
        OrderLine.Create(Guid.NewGuid(), this.product2, 1, 900).Value
    ]).Value;

    /// <summary>
    /// Проверяет оплату только подтверждённых товаров и идемпотентное завершение списания.
    /// </summary>
    [Fact]
    public void PartialReservationChargesOnlyConfirmedLinesAndCaptureIsIdempotent()
    {
        var order = CreateOrder();
        var authorization = Guid.NewGuid();
        Assert.True(order.ApplyReservationResult(new HashSet<Guid> { this.product1 }));
        Assert.Equal(300, order.AuthorizationAmountKopecks());
        Assert.False(order.ApplyReservationResult(new HashSet<Guid> { this.product2 }));
        Assert.True(order.ApplyAuthorizationResult(AuthorizationOutcome.Authorized, authorization));
        Assert.True(order.ApplyAllocationResult());
        Assert.False(order.ApplyCaptureResult(Guid.NewGuid(), Guid.NewGuid()));
        Assert.True(order.ApplyCaptureResult(authorization, Guid.NewGuid()));
        Assert.False(order.ApplyCaptureResult(authorization, Guid.NewGuid()));
        Assert.Equal(OrderStatus.Completed, order.Status);
        var completed = Assert.Single(order.Events);
        var payload = JsonSerializer.SerializeToElement(completed.ToPayload());
        var item = Assert.Single(payload.GetProperty("items").EnumerateArray());
        Assert.Equal(this.product1, item.GetProperty("product_id").GetGuid());
        Assert.Equal(2, item.GetProperty("quantity").GetInt32());
    }

    /// <summary>
    /// Проверяет отказ при пустом резерве и компенсацию отклонённого платежа.
    /// </summary>
    [Fact]
    public void NoReservationFailsAndPaymentDeclineCompensates()
    {
        var empty = CreateOrder();
        Assert.True(empty.ApplyReservationResult(new HashSet<Guid>()));
        Assert.Equal(OrderStatus.Failed, empty.Status);
        Assert.Equal("NO_ITEMS_AVAILABLE", empty.FailureReason);
        var declined = CreateOrder();
        declined.ApplyReservationResult(new HashSet<Guid> { this.product1 });
        Assert.True(declined.ApplyAuthorizationResult(AuthorizationOutcome.Declined, Guid.NewGuid()));
        Assert.Equal(SagaStep.Compensating, declined.Step);
        Assert.Equal(ReservationReleaseOutcome.CompensationCompleted,
            declined.ApplyReservationRelease(ReleaseReason.Manual));
        Assert.False(declined.CompleteCompensation());
    }

    /// <summary>
    /// Проверяет компенсацию позднего успешного резервирования после отмены.
    /// </summary>
    [Fact]
    public void CancelDuringReservationCompensatesLateSuccess()
    {
        var order = CreateOrder();
        Assert.True(order.Cancel());
        Assert.True(order.ApplyReservationResult(new HashSet<Guid> { this.product1 }));
        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Equal(SagaStep.Compensating, order.Step);
        Assert.Single(order.Lines);
    }

    /// <summary>
    /// Проверяет запрет отмены и истечения заказа во время списания.
    /// </summary>
    [Fact]
    public void CaptureInFlightCannotBeCancelledOrExpired()
    {
        var order = CreateOrder();
        order.ApplyReservationResult(new HashSet<Guid> { this.product1 });
        order.ApplyAuthorizationResult(AuthorizationOutcome.Authorized, Guid.NewGuid());
        order.ApplyAllocationResult();
        Assert.False(order.Cancel());
        Assert.False(order.Expire());
        Assert.Equal(OrderStatus.Pending, order.Status);
    }

    /// <summary>
    /// Проверяет однократное сохранение поздней авторизации после отмены.
    /// </summary>
    [Fact]
    public void LateAuthorizationAfterCancellationIsRecordedOnlyOnce()
    {
        var order = CreateOrder();
        order.Cancel();
        Assert.True(order.RecordLateAuthorization(Guid.NewGuid()));
        Assert.False(order.RecordLateAuthorization(Guid.NewGuid()));
    }
}
