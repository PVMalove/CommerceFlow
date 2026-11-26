using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Decorators;
using ProductsFlow.Order.Application.Orders.Commands;
using ProductsFlow.Order.Application.Sagas.Commands;
using ProductsFlow.Order.Application.Tests.Fakes;
using ProductsFlow.Order.Application.Views;
using CartAggregate = ProductsFlow.Order.Domain.Aggregates.Cart;
using ProductsFlow.Order.Domain.DomainEvents;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Domain.ValueObjects;
using OrderAggregate = ProductsFlow.Order.Domain.Aggregates.Order;

namespace ProductsFlow.Order.Application.Tests;

/// <summary>
/// Модульные тесты координаторов саги (резервирование, авторизация, выделение, списание с Kafka-ready <see cref="OrderCompleted"/>,
/// поздняя авторизация, возврат корзины) и метрик 3-слойного конвейера Scrutor.
/// </summary>
public sealed class SagaCoordinationAndPipelineTests
{
    private static (ServiceProvider Provider, InMemoryOrderApplicationHarness Harness) BuildSut()
    {
        var harness = new InMemoryOrderApplicationHarness();
        var services = new ServiceCollection();
        services.AddSingleton(harness.Clock);
        services.AddSingleton<ICheckoutQuoteProvider>(harness);
        services.AddSingleton<ICheckoutTransactionFactory>(harness);
        services.AddSingleton<ICheckoutUnitOfWorkFactory>(harness);
        services.AddOrderAllUseCases();
        var provider = services.BuildServiceProvider(new ServiceProviderOptions
            { ValidateScopes = true, ValidateOnBuild = true });
        return (provider, harness);
    }

    /// <summary>
    /// Проверяет полный путь саги от частичного резервирования до списания и публикации Kafka-ready <see cref="OrderCompleted"/>.
    /// </summary>
    [Fact]
    public async Task HappyPathSagaCoordinatesCartOutboxAndEmitsKafkaReadyOrderCompleted()
    {
        var (provider, harness) = BuildSut();
        await using var _ = provider;

        var userId = Guid.NewGuid();
        var confirmedProduct = ProductId.Create(Guid.NewGuid()).Value;
        var unavailableProduct = ProductId.Create(Guid.NewGuid()).Value;

        var order = OrderAggregate.Create(
            OrderId.NewId(),
            CustomerId.Create(userId).Value,
            [
                OrderLine.CreateFromKopecks(Guid.NewGuid(), confirmedProduct.Value, 2, 1500).Value,
                OrderLine.CreateFromKopecks(Guid.NewGuid(), unavailableProduct.Value, 1, 9000).Value
            ],
            InMemoryOrderApplicationHarness.FixedUtcNow).Value;

        var cart = CartAggregate.Create(CartId.NewId(), CustomerId.Create(userId).Value,
            InMemoryOrderApplicationHarness.FixedUtcNow).Value;
        cart.AddLine(CartLineId.NewId(), confirmedProduct, LineQuantity.Create(2).Value,
            InMemoryOrderApplicationHarness.FixedUtcNow);
        cart.AddLine(CartLineId.NewId(), unavailableProduct, LineQuantity.Create(1).Value,
            InMemoryOrderApplicationHarness.FixedUtcNow);
        cart.LockForCheckout(order.Id);

        harness.OrdersById[order.Id.Value] = order;
        harness.CartsByUser[userId] = cart;

        var reserve = provider.GetRequiredService<ICommandHandler<ApplyReservationResultCommand, OrderView>>();
        var authorize = provider.GetRequiredService<ICommandHandler<ApplyAuthorizationResultCommand, OrderView>>();
        var allocate = provider.GetRequiredService<ICommandHandler<ApplyAllocationResultCommand, OrderView>>();
        var capture = provider.GetRequiredService<ICommandHandler<ApplyCaptureResultCommand, OrderView>>();

        var r1 = await reserve.Handle(new ApplyReservationResultCommand(order.Id.Value, [confirmedProduct.Value]),
            CancellationToken.None);
        Assert.Equal(SagaStep.AwaitingAuthorization, r1.Value.Step);
        Assert.Equal(30.00m, r1.Value.TotalAmount);
        var remainingCartLine = Assert.Single(harness.CartsByUser[userId].Lines);
        Assert.Equal(unavailableProduct, remainingCartLine.ProductId);
        Assert.Equal(CartAggregate.InsufficientStock, remainingCartLine.UnavailableReason);

        var authId = Guid.NewGuid();
        var r2 = await authorize.Handle(
            new ApplyAuthorizationResultCommand(order.Id.Value, AuthorizationOutcome.Authorized, authId),
            CancellationToken.None);
        Assert.Equal(SagaStep.AwaitingAllocation, r2.Value.Step);
        Assert.Contains($"allocate:{order.Id.Value}", harness.OutboxCommands);

        var r3 = await allocate.Handle(new ApplyAllocationResultCommand(order.Id.Value), CancellationToken.None);
        Assert.Equal(SagaStep.AwaitingCapture, r3.Value.Step);
        Assert.Contains($"capture:{order.Id.Value}:{authId}", harness.OutboxCommands);

        var causationId = Guid.NewGuid();
        var r4 = await capture.Handle(
            new ApplyCaptureResultCommand(order.Id.Value, authId, causationId),
            CancellationToken.None);
        Assert.Equal(OrderStatus.Completed, r4.Value.Status);
        Assert.Equal(SagaStep.Captured, r4.Value.Step);

        var completedEvent = Assert.IsType<OrderCompleted>(Assert.Single(harness.PublishedDomainEvents));
        Assert.Equal(OrderEventType.DefaultOrderEventsTopic, completedEvent.Topic);
        Assert.Equal(order.Id.Value.ToString("D"), completedEvent.PartitionKey);
        Assert.Equal(InMemoryOrderApplicationHarness.FixedUtcNow, completedEvent.OccurredOnUtc);
    }

    /// <summary>
    /// Проверяет позднюю авторизацию после отмены (однократный void) и возврат строк в корзину при истечении резерва.
    /// </summary>
    [Fact]
    public async Task LateAuthorizationEnqueuesVoidOnceAndReservationReleaseReturnsOrderLines()
    {
        var (provider, harness) = BuildSut();
        await using var _ = provider;

        var userId = Guid.NewGuid();
        var productId = ProductId.Create(Guid.NewGuid()).Value;
        var order = OrderAggregate.Create(
            OrderId.NewId(),
            CustomerId.Create(userId).Value,
            [OrderLine.CreateFromKopecks(Guid.NewGuid(), productId.Value, 3, 200).Value],
            InMemoryOrderApplicationHarness.FixedUtcNow).Value;
        harness.OrdersById[order.Id.Value] = order;

        var cancel = provider.GetRequiredService<ICommandHandler<CancelOrderCommand, OrderView>>();
        var authorize = provider.GetRequiredService<ICommandHandler<ApplyAuthorizationResultCommand, OrderView>>();
        var release = provider.GetRequiredService<ICommandHandler<ApplyReservationReleaseCommand, OrderView>>();

        await cancel.Handle(new CancelOrderCommand(new Actor(userId, ActorRole.User), order.Id.Value),
            CancellationToken.None);

        var lateAuthId = Guid.NewGuid();
        await authorize.Handle(
            new ApplyAuthorizationResultCommand(order.Id.Value, AuthorizationOutcome.Authorized, lateAuthId),
            CancellationToken.None);
        await authorize.Handle(
            new ApplyAuthorizationResultCommand(order.Id.Value, AuthorizationOutcome.Authorized, Guid.NewGuid()),
            CancellationToken.None);

        Assert.Single(harness.OutboxCommands,
            cmd => cmd.StartsWith($"void:{order.Id.Value}:", StringComparison.Ordinal));

        // Новый заказ на этапе AwaitingAuthorization: при истечении резерва строки возвращаются в корзину.
        var expiring = OrderAggregate.Create(
            OrderId.NewId(),
            CustomerId.Create(userId).Value,
            [OrderLine.CreateFromKopecks(Guid.NewGuid(), productId.Value, 2, 200).Value],
            InMemoryOrderApplicationHarness.FixedUtcNow).Value;
        expiring.ApplyReservationResult(new HashSet<ProductId> { productId });
        harness.OrdersById[expiring.Id.Value] = expiring;

        var expired = await release.Handle(
            new ApplyReservationReleaseCommand(expiring.Id.Value, ReleaseReason.Expired),
            CancellationToken.None);
        Assert.Equal(OrderStatus.Expired, expired.Value.Status);
        var returnedLine = Assert.Single(harness.CartsByUser[userId].Lines);
        Assert.Equal(2, returnedLine.Quantity.Value);
        Assert.Equal(OrderFailureReason.ReservationExpired.Name, returnedLine.UnavailableReason);
    }

    /// <summary>
    /// Проверяет, что <see cref="MetricsCommandHandlerDecorator{TCommand, TResponse}"/> записывает метрики
    /// <c>order.cqrs.requests</c> и <c>order.cqrs.duration_ms</c> с низкокардинальными тегами на успехе и отказе валидации.
    /// </summary>
    [Fact]
    public async Task PipelineRecordsMetricsForBothSuccessAndValidationFailure()
    {
        var (provider, harness) = BuildSut();
        await using var _ = provider;

        var recorded = new ConcurrentBag<(string Handler, string Outcome, string ErrorType)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == OrderApplicationMetrics.MeterName && instrument.Name == "order.cqrs.requests")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            var dict = tags.ToArray().ToDictionary(pair => pair.Key, pair => pair.Value?.ToString() ?? string.Empty);
            recorded.Add((dict["handler"], dict["outcome"], dict["error_type"]));
        });
        listener.Start();

        var handler = provider.GetRequiredService<ICommandHandler<ApplyAllocationResultCommand, OrderView>>();

        // Отказ валидации (пустой OrderId) не открывает транзакцию, но фиксируется в метриках как Validation failure.
        var invalid = await handler.Handle(new ApplyAllocationResultCommand(Guid.Empty), CancellationToken.None);
        Assert.True(invalid.IsFailure);
        Assert.Equal(0, harness.BeginCalls);

        // Успешный путь.
        var productId = ProductId.Create(Guid.NewGuid()).Value;
        var order = OrderAggregate.Create(
            OrderId.NewId(),
            CustomerId.Create(Guid.NewGuid()).Value,
            [OrderLine.CreateFromKopecks(Guid.NewGuid(), productId.Value, 1, 100).Value],
            InMemoryOrderApplicationHarness.FixedUtcNow).Value;
        order.ApplyReservationResult(new HashSet<ProductId> { productId });
        order.ApplyAuthorizationResult(AuthorizationOutcome.Authorized,
            PaymentAuthorizationId.Create(Guid.NewGuid()).Value);
        harness.OrdersById[order.Id.Value] = order;

        var ok = await handler.Handle(new ApplyAllocationResultCommand(order.Id.Value), CancellationToken.None);
        Assert.True(ok.IsSuccess);

        Assert.Contains(("ApplyAllocationResultCommand", "failure", "Validation"), recorded);
        Assert.Contains(("ApplyAllocationResultCommand", "success", "none"), recorded);
    }
}
