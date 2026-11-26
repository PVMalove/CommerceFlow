using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Cart.Commands;
using ProductsFlow.Order.Application.Cart.Queries;
using ProductsFlow.Order.Application.Orders.Commands;
using ProductsFlow.Order.Application.Orders.Queries;
using ProductsFlow.Order.Application.Tests.Fakes;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Domain.ValueObjects;
using OrderAggregate = ProductsFlow.Order.Domain.Aggregates.Order;

namespace ProductsFlow.Order.Application.Tests;

/// <summary>
/// Модульные тесты прикладных сценариев корзины (<c>Cart</c>) и управления заказами (<c>Orders</c>).
/// </summary>
public sealed class CartAndOrderUseCasesTests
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
    /// Проверяет полный цикл операций корзины (Add, Get, Update, Remove) и делегирование валидации VO через <c>MustBeValueObject</c>.
    /// </summary>
    [Fact]
    public async Task CartUseCasesSupportCrudAndValidateViaDomainValueObjects()
    {
        var (provider, harness) = BuildSut();
        await using var _ = provider;

        var add = provider.GetRequiredService<ICommandHandler<AddCartLineCommand, CartView>>();
        var update = provider.GetRequiredService<ICommandHandler<UpdateCartLineQuantityCommand, CartView>>();
        var remove = provider.GetRequiredService<ICommandHandler<RemoveCartLineCommand>>();
        var get = provider.GetRequiredService<IQueryHandler<GetCartQuery, CartView>>();

        var actor = new Actor(Guid.NewGuid(), ActorRole.User);
        var productId = Guid.NewGuid();

        // Ошибка валидации VO перехватывается декоратором до открытия транзакции.
        var badQty = await add.Handle(new AddCartLineCommand(actor, productId, 0), CancellationToken.None);
        Assert.Equal("invalid_line_quantity", badQty.Error.Code);
        Assert.Equal(0, harness.BeginCalls);

        var emptyCart = await get.Handle(new GetCartQuery(actor), CancellationToken.None);
        Assert.True(emptyCart.IsSuccess);
        Assert.Empty(emptyCart.Value.Lines);

        var added = await add.Handle(new AddCartLineCommand(actor, productId, 2), CancellationToken.None);
        Assert.True(added.IsSuccess);
        var line = Assert.Single(added.Value.Lines);
        Assert.Equal(2, line.Quantity);

        var updated = await update.Handle(new UpdateCartLineQuantityCommand(actor, line.Id, 5), CancellationToken.None);
        Assert.True(updated.IsSuccess);
        Assert.Equal(5, Assert.Single(updated.Value.Lines).Quantity);

        var removed = await remove.Handle(new RemoveCartLineCommand(actor, line.Id), CancellationToken.None);
        Assert.True(removed.IsSuccess);

        var afterRemove = await get.Handle(new GetCartQuery(actor), CancellationToken.None);
        Assert.Empty(afterRemove.Value.Lines);
    }

    /// <summary>
    /// Проверяет авторизацию чтения заказа (владелец, администратор, чужой пользователь) и отмену до/после Pivot (<c>AwaitingCapture</c>).
    /// </summary>
    [Fact]
    public async Task OrderManagementEnforcesAuthorizationAndPivotCancellationRules()
    {
        var (provider, harness) = BuildSut();
        await using var _ = provider;

        var getOrder = provider.GetRequiredService<IQueryHandler<GetOrderQuery, OrderView>>();
        var cancelOrder = provider.GetRequiredService<ICommandHandler<CancelOrderCommand, OrderView>>();

        var ownerId = Guid.NewGuid();
        var otherUser = new Actor(Guid.NewGuid(), ActorRole.User);
        var owner = new Actor(ownerId, ActorRole.User);
        var admin = new Actor(Guid.NewGuid(), ActorRole.Admin);
        var productId = ProductId.Create(Guid.NewGuid()).Value;

        var order = OrderAggregate.Create(
            OrderId.NewId(),
            CustomerId.Create(ownerId).Value,
            [OrderLine.CreateFromKopecks(Guid.NewGuid(), productId.Value, 2, 500).Value],
            InMemoryOrderApplicationHarness.FixedUtcNow).Value;
        order.ApplyReservationResult(new HashSet<ProductId> { productId });
        var authId = PaymentAuthorizationId.Create(Guid.NewGuid()).Value;
        order.ApplyAuthorizationResult(AuthorizationOutcome.Authorized, authId);
        harness.OrdersById[order.Id.Value] = order;

        // Владелец и админ видят заказ, чужой пользователь получает order_forbidden.
        Assert.True((await getOrder.Handle(new GetOrderQuery(owner, order.Id.Value), CancellationToken.None))
            .IsSuccess);
        Assert.True((await getOrder.Handle(new GetOrderQuery(admin, order.Id.Value), CancellationToken.None))
            .IsSuccess);
        Assert.Equal("order_forbidden",
            (await getOrder.Handle(new GetOrderQuery(otherUser, order.Id.Value), CancellationToken.None)).Error.Code);

        // Отмена на этапе AwaitingAllocation переводит заказ в Compensating и ставит в outbox release + void.
        var cancelled = await cancelOrder.Handle(new CancelOrderCommand(owner, order.Id.Value), CancellationToken.None);
        Assert.True(cancelled.IsSuccess);
        Assert.Equal(OrderStatus.Cancelled, cancelled.Value.Status);
        Assert.Equal(SagaStep.Compensating, cancelled.Value.Step);
        Assert.Contains($"release:{order.Id.Value}", harness.OutboxCommands);
        Assert.Contains($"void:{order.Id.Value}:{authId.Value}", harness.OutboxCommands);

        // Заказ на этапе AwaitingCapture (после Pivot) отменить нельзя.
        var pivotOrder = OrderAggregate.Create(
            OrderId.NewId(),
            CustomerId.Create(ownerId).Value,
            [OrderLine.CreateFromKopecks(Guid.NewGuid(), productId.Value, 1, 500).Value],
            InMemoryOrderApplicationHarness.FixedUtcNow).Value;
        pivotOrder.ApplyReservationResult(new HashSet<ProductId> { productId });
        pivotOrder.ApplyAuthorizationResult(AuthorizationOutcome.Authorized, authId);
        pivotOrder.ApplyAllocationResult();
        harness.OrdersById[pivotOrder.Id.Value] = pivotOrder;

        var cannotCancel =
            await cancelOrder.Handle(new CancelOrderCommand(owner, pivotOrder.Id.Value), CancellationToken.None);
        Assert.Equal("order_cannot_be_cancelled", cannotCancel.Error.Code);
    }
}
