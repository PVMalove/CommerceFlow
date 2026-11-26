using System.Text.Json;
using ProductsFlow.Order.Domain.DomainEvents;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Tests;

/// <summary>
/// Проверки бизнес-инвариантов и переходов оркестратора саги агрегата <see cref="Aggregates.Order"/>.
/// </summary>
public sealed class OrderTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
    private static readonly DateTimeOffset CompletedAt = DateTimeOffset.Parse("2026-01-01T00:05:00Z");

    private readonly ProductId product1 = ProductId.Create(Guid.NewGuid()).Value;
    private readonly ProductId product2 = ProductId.Create(Guid.NewGuid()).Value;

    private Aggregates.Order CreateOrder() => Aggregates.Order.Create(
        OrderId.NewId(),
        CustomerId.Create(Guid.NewGuid()).Value,
        [
            OrderLine.CreateFromKopecks(Guid.NewGuid(), product1.Value, 2, 150).Value,
            OrderLine.CreateFromKopecks(Guid.NewGuid(), product2.Value, 1, 900).Value
        ],
        Now).Value;

    /// <summary>
    /// Проверяет оплату только подтверждённых товаров, идемпотентное завершение списания и Kafka-ready событие <see cref="OrderCompleted"/>.
    /// </summary>
    [Fact]
    public void PartialReservationChargesOnlyConfirmedLinesAndCaptureIsIdempotent()
    {
        var order = CreateOrder();
        var authorization = PaymentAuthorizationId.Create(Guid.NewGuid()).Value;
        var causationId = Guid.NewGuid();

        Assert.True(order.ApplyReservationResult(new HashSet<ProductId> { product1 }));
        Assert.Equal(300L, order.AuthorizationAmountKopecks().Value);
        Assert.Equal(3.00m, order.CalculateTotalAmount().Value.Value);
        Assert.False(order.ApplyReservationResult(new HashSet<ProductId> { product2 }));
        Assert.True(order.ApplyAuthorizationResult(AuthorizationOutcome.Authorized, authorization));
        Assert.True(order.ApplyAllocationResult());
        Assert.False(order.ApplyCaptureResult(PaymentAuthorizationId.Create(Guid.NewGuid()).Value, causationId,
            CompletedAt));
        Assert.False(order.ApplyCaptureResult(authorization, Guid.Empty, CompletedAt));
        Assert.False(order.ApplyCaptureResult(authorization, causationId, default));
        Assert.True(order.ApplyCaptureResult(authorization, causationId, CompletedAt));
        Assert.False(order.ApplyCaptureResult(authorization, causationId, CompletedAt));

        Assert.Equal(OrderStatus.Completed, order.Status);
        Assert.Equal(SagaStep.Captured, order.Step);

        var completed = Assert.IsType<OrderCompleted>(Assert.Single(order.Events));
        Assert.Equal(OrderEventType.Completed.Name, completed.EventType);
        Assert.Equal(OrderEventType.Completed.DefaultTopic, completed.Topic);
        Assert.Equal(order.Id.Value.ToString("D"), completed.PartitionKey);
        Assert.Equal(completed.EventId.ToString("D"), completed.IdempotencyKey);
        Assert.Equal(CompletedAt, completed.OccurredOnUtc);

        var payload = JsonSerializer.SerializeToElement(completed.ToPayload());
        Assert.Equal(causationId.ToString("D"), payload.GetProperty("causation_id").GetString());
        Assert.Equal(order.Id.Value.ToString("D"), payload.GetProperty("partition_key").GetString());
        Assert.Equal(3.00m, payload.GetProperty("total_amount").GetDecimal());
        Assert.Equal(300L, payload.GetProperty("total_amount_kopecks").GetInt64());

        var item = Assert.Single(payload.GetProperty("items").EnumerateArray());
        Assert.Equal(product1.Value, item.GetProperty("product_id").GetGuid());
        Assert.Equal(2, item.GetProperty("quantity").GetInt32());
        Assert.Equal(1.50m, item.GetProperty("unit_price").GetDecimal());
        Assert.Equal(150L, item.GetProperty("unit_price_kopecks").GetInt64());

        var pulled = order.PullEvents();
        Assert.Single(pulled);
        Assert.Empty(order.Events);
    }

    /// <summary>
    /// Проверяет отказ при пустом резерве и компенсацию отклонённого либо просроченного платежа.
    /// </summary>
    [Fact]
    public void NoReservationFailsAndPaymentDeclineOrTimeoutCompensates()
    {
        var empty = CreateOrder();
        Assert.True(empty.ApplyReservationResult(new HashSet<ProductId>()));
        Assert.Equal(OrderStatus.Failed, empty.Status);
        Assert.Equal(SagaStep.ReservationFailed, empty.Step);
        Assert.Equal(OrderFailureReason.NoItemsAvailable.Name, empty.FailureReason);
        Assert.Equal(OrderFailureReason.NoItemsAvailable, empty.FailureReasonKind);

        var declined = CreateOrder();
        declined.ApplyReservationResult(new HashSet<ProductId> { product1 });
        Assert.True(declined.ApplyAuthorizationResult(AuthorizationOutcome.Declined,
            PaymentAuthorizationId.Create(Guid.NewGuid()).Value));
        Assert.Equal(OrderStatus.Failed, declined.Status);
        Assert.Equal(OrderFailureReason.PaymentDeclined, declined.FailureReasonKind);
        Assert.Equal(SagaStep.Compensating, declined.Step);
        Assert.Equal(ReservationReleaseOutcome.CompensationCompleted,
            declined.ApplyReservationRelease(ReleaseReason.Manual));
        Assert.Equal(SagaStep.Compensated, declined.Step);
        Assert.False(declined.CompleteCompensation());

        var timedOut = CreateOrder();
        timedOut.ApplyReservationResult(new HashSet<ProductId> { product1 });
        Assert.True(timedOut.ApplyAuthorizationResult(AuthorizationOutcome.TimedOut, default));
        Assert.Equal(OrderFailureReason.PaymentTimedOut, timedOut.FailureReasonKind);
        Assert.Equal(SagaStep.Compensating, timedOut.Step);
    }

    /// <summary>
    /// Проверяет компенсацию позднего успешного резервирования после отмены покупателем.
    /// </summary>
    [Fact]
    public void CancelDuringReservationCompensatesLateSuccess()
    {
        var order = CreateOrder();
        Assert.True(order.Cancel());
        Assert.Equal(OrderFailureReason.CancelledByCustomer, order.FailureReasonKind);
        Assert.True(order.ApplyReservationResult(new HashSet<ProductId> { product1 }));
        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Equal(SagaStep.Compensating, order.Step);
        Assert.Single(order.Lines);
    }

    /// <summary>
    /// Проверяет запрет отмены и истечения заказа после перехода к списанию.
    /// </summary>
    [Fact]
    public void CaptureInFlightCannotBeCancelledOrExpired()
    {
        var order = CreateOrder();
        order.ApplyReservationResult(new HashSet<ProductId> { product1 });
        order.ApplyAuthorizationResult(AuthorizationOutcome.Authorized,
            PaymentAuthorizationId.Create(Guid.NewGuid()).Value);
        order.ApplyAllocationResult();
        Assert.False(order.Cancel());
        Assert.False(order.Expire());
        Assert.Equal(OrderStatus.Pending, order.Status);
    }

    /// <summary>
    /// Проверяет однократное сохранение поздней авторизации PSP после отмены заказа.
    /// </summary>
    [Fact]
    public void LateAuthorizationAfterCancellationIsRecordedOnlyOnce()
    {
        var order = CreateOrder();
        order.Cancel();
        Assert.False(order.RecordLateAuthorization(default));
        Assert.True(order.RecordLateAuthorization(PaymentAuthorizationId.Create(Guid.NewGuid()).Value));
        Assert.False(order.RecordLateAuthorization(PaymentAuthorizationId.Create(Guid.NewGuid()).Value));
    }
}
