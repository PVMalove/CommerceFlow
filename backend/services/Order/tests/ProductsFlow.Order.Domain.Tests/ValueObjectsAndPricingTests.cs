using ProductsFlow.Order.Domain.DomainEvents;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.Services;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Tests;

/// <summary>
/// Проверки Value Objects (<c>readonly record struct</c>), денежной арифметики <see cref="Money"/>,
/// Smart Enums (<see cref="OrderFailureReason"/>, <see cref="OrderEventType"/>) и доменных политик Order.
/// </summary>
public sealed class ValueObjectsAndPricingTests
{
    /// <summary>
    /// Проверяет защиту всех <c>readonly record struct</c> идентификаторов и <see cref="LineQuantity"/> от <c>default(T)</c>.
    /// </summary>
    [Fact]
    public void StructValueObjectsRejectEmptyAndProtectAgainstDefault()
    {
        Assert.True(default(OrderId).IsEmpty);
        Assert.True(default(CartId).IsEmpty);
        Assert.True(default(CustomerId).IsEmpty);
        Assert.True(default(OrderLineId).IsEmpty);
        Assert.True(default(CartLineId).IsEmpty);
        Assert.True(default(ProductId).IsEmpty);
        Assert.True(default(PaymentAuthorizationId).IsEmpty);
        Assert.True(default(LineQuantity).IsEmpty);

        Assert.Equal("invalid_order_id", OrderId.Create(Guid.Empty).Error.Code);
        Assert.Equal("invalid_cart_id", CartId.Create(Guid.Empty).Error.Code);
        Assert.Equal("invalid_customer_id", CustomerId.Create(Guid.Empty).Error.Code);
        Assert.Equal("invalid_order_line_id", OrderLineId.Create(Guid.Empty).Error.Code);
        Assert.Equal("invalid_cart_line_id", CartLineId.Create(Guid.Empty).Error.Code);
        Assert.Equal("invalid_product_id", ProductId.Create(Guid.Empty).Error.Code);
        Assert.Equal("invalid_payment_authorization_id", PaymentAuthorizationId.Create(Guid.Empty).Error.Code);
        Assert.Equal("invalid_line_quantity", LineQuantity.Create(0).Error.Code);
        Assert.Equal("invalid_line_quantity", LineQuantity.Create(-5).Error.Code);

        var maxQty = LineQuantity.Create(int.MaxValue).Value;
        Assert.Equal("line_quantity_overflow", maxQty.Add(LineQuantity.Create(1).Value).Error.Code);
    }

    /// <summary>
    /// Проверяет точную денежную арифметику <see cref="Money"/>, конвертацию в копейки с <see cref="MidpointRounding.AwayFromZero"/> и защиту от переполнения.
    /// </summary>
    [Fact]
    public void MoneyCalculatesDecimalPricesConvertsKopecksAwayFromZeroAndDetectsOverflow()
    {
        Assert.Equal("invalid_money", Money.Create(-0.01m).Error.Code);
        Assert.Equal("invalid_money", Money.FromKopecks(-1).Error.Code);

        var fromKopecks = Money.FromKopecks(19995).Value;
        Assert.Equal(199.95m, fromKopecks.Value);
        Assert.Equal(19995L, fromKopecks.ToKopecks().Value);

        // MidpointRounding.AwayFromZero: 10.005 -> 1001 коп., 10.015 -> 1002 коп. (в отличие от ToEven!).
        Assert.Equal(1001L, Money.Create(10.005m).Value.ToKopecks().Value);
        Assert.Equal(1002L, Money.Create(10.015m).Value.ToKopecks().Value);

        var huge = Money.Create(decimal.MaxValue).Value;
        Assert.Equal("money_overflow", huge.Add(Money.Create(1m).Value).Error.Code);
        Assert.Equal("money_overflow", huge.Multiply(LineQuantity.Create(2).Value).Error.Code);
        Assert.Equal("money_overflow", huge.ToKopecks().Error.Code);

        var lines = new[]
        {
            OrderLine.Create(OrderLineId.NewId(), ProductId.Create(Guid.NewGuid()).Value, LineQuantity.Create(3).Value,
                Money.Create(12.345m).Value).Value,
            OrderLine.Create(OrderLineId.NewId(), ProductId.Create(Guid.NewGuid()).Value, LineQuantity.Create(2).Value,
                Money.Create(10.00m).Value).Value
        };

        var total = OrderPricingService.CalculateTotal(lines);
        Assert.True(total.IsSuccess);
        Assert.Equal(57.035m, total.Value.Value);
        Assert.Equal(5704L, OrderPricingService.CalculateAuthorizationAmountKopecks(lines).Value);
    }

    /// <summary>
    /// Проверяет поведение Smart Enums <see cref="OrderFailureReason"/> и <see cref="OrderEventType"/>
    /// с O(1)-поиском через <c>FrozenDictionary</c>.
    /// </summary>
    [Fact]
    public void SmartEnumsExposeMetadataAndResolveNamesViaFrozenDictionary()
    {
        Assert.Equal(5, OrderFailureReason.All.Count);
        Assert.True(OrderFailureReason.TryFromName("PAYMENT_DECLINED", out var declined));
        Assert.Same(OrderFailureReason.PaymentDeclined, declined);
        Assert.True(declined!.RequiresCompensation);
        Assert.False(declined.IsCustomerInitiated);

        Assert.True(OrderFailureReason.CancelledByCustomer.IsCustomerInitiated);
        Assert.False(OrderFailureReason.NoItemsAvailable.RequiresCompensation);
        Assert.False(OrderFailureReason.TryFromName("UNKNOWN_REASON", out _));
        Assert.False(OrderFailureReason.TryFromName(null, out _));

        Assert.Single(OrderEventType.All);
        Assert.True(OrderEventType.TryFromName("order.completed.v1", out var completed));
        Assert.Same(OrderEventType.Completed, completed);
        Assert.Equal("productsflow.order.events.v1", completed!.DefaultTopic);
        Assert.Equal(1, completed.SchemaVersion);
    }

    /// <summary>
    /// Проверяет, что все конкретные реализации <see cref="OrderDomainEvent"/> объявлены <c>sealed</c>,
    /// а конструктор отклоняет пустые идентификаторы и <c>default(DateTimeOffset)</c>.
    /// </summary>
    [Fact]
    public void DomainEventsAreSealedAndValidateRequiredKafkaMetadata()
    {
        var nonSealedEvents = typeof(OrderDomainEvent).Assembly
            .GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false }
                           && typeof(OrderDomainEvent).IsAssignableFrom(type)
                           && !type.IsSealed)
            .ToArray();
        Assert.Empty(nonSealedEvents);

        var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        Assert.Throws<ArgumentException>(() => new OrderCompleted(default, Guid.NewGuid(), now));
        Assert.Throws<ArgumentException>(() => new OrderCompleted(OrderId.NewId(), Guid.Empty, now));
        Assert.Throws<ArgumentException>(() => new OrderCompleted(OrderId.NewId(), Guid.NewGuid(), default));
    }

    /// <summary>
    /// Проверяет политику допустимости переходов оркестратора саги <see cref="OrderSagaTransitionPolicy"/>.
    /// </summary>
    [Fact]
    public void SagaTransitionPolicyEnforcesCancellationAndLateAuthorizationRules()
    {
        Assert.True(OrderSagaTransitionPolicy.CanCancelOrExpire(OrderStatus.Pending, SagaStep.AwaitingReservation));
        Assert.True(OrderSagaTransitionPolicy.CanCancelOrExpire(OrderStatus.Pending, SagaStep.AwaitingAuthorization));
        Assert.True(OrderSagaTransitionPolicy.CanCancelOrExpire(OrderStatus.Pending, SagaStep.AwaitingAllocation));
        Assert.False(OrderSagaTransitionPolicy.CanCancelOrExpire(OrderStatus.Pending, SagaStep.AwaitingCapture));
        Assert.False(OrderSagaTransitionPolicy.CanCancelOrExpire(OrderStatus.Completed, SagaStep.Captured));

        Assert.False(OrderSagaTransitionPolicy.RequiresImmediateCompensationOnCancel(SagaStep.AwaitingReservation));
        Assert.True(OrderSagaTransitionPolicy.RequiresImmediateCompensationOnCancel(SagaStep.AwaitingAuthorization));
        Assert.True(OrderSagaTransitionPolicy.RequiresImmediateCompensationOnCancel(SagaStep.AwaitingAllocation));

        Assert.True(OrderSagaTransitionPolicy.CanRecordLateAuthorization(OrderStatus.Cancelled, null));
        Assert.True(OrderSagaTransitionPolicy.CanRecordLateAuthorization(OrderStatus.Expired, null));
        Assert.False(OrderSagaTransitionPolicy.CanRecordLateAuthorization(OrderStatus.Pending, null));
        Assert.False(OrderSagaTransitionPolicy.CanRecordLateAuthorization(OrderStatus.Cancelled,
            PaymentAuthorizationId.Create(Guid.NewGuid()).Value));
    }
}
