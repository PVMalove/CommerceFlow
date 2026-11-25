using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Authorization;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Orders.Commands;

/// <summary>
/// Отменяет заказ до этапа списания, атомарно ставит компенсационные команды склада/PSP в outbox и разблокирует корзину.
/// </summary>
/// <param name="unitOfWorkFactory">Фабрика транзакций сервиса Order.</param>
/// <param name="authorizer">Политика проверки прав владельца или администратора.</param>
/// <param name="mapper">Проектор агрегата заказа в <see cref="OrderView"/>.</param>
public sealed class CancelOrderCommandHandler(
    ICheckoutUnitOfWorkFactory unitOfWorkFactory,
    OrderAuthorizer authorizer,
    OrderViewMapper mapper)
    : ICommandHandler<CancelOrderCommand, OrderView>
{
    /// <inheritdoc />
    public async Task<Result<OrderView, DomainError>> Handle(
        CancelOrderCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.Actor is null || command.Actor.Id == Guid.Empty)
        {
            return Result.Failure<OrderView, DomainError>(OrderApplicationErrors.InvalidActor());
        }

        var orderId = OrderId.Create(command.OrderId);
        if (orderId.IsFailure)
        {
            return Result.Failure<OrderView, DomainError>(orderId.Error);
        }

        await using var unit = await unitOfWorkFactory.BeginAsync(cancellationToken);
        var order = await unit.Orders.GetLockedByIdAsync(orderId.Value.Value, cancellationToken);
        if (order is null)
        {
            return Result.Failure<OrderView, DomainError>(OrderApplicationErrors.OrderNotFound());
        }

        var authorized = authorizer.EnsureOwnerOrAdmin(command.Actor, order.UserId);
        if (authorized.IsFailure)
        {
            return Result.Failure<OrderView, DomainError>(authorized.Error);
        }

        var wasAwaitingReservation = order.Step == SagaStep.AwaitingReservation;
        if (!order.Cancel())
        {
            return Result.Failure<OrderView, DomainError>(OrderApplicationErrors.OrderCannotBeCancelled());
        }

        if (order.Step == SagaStep.Compensating)
        {
            await unit.SagaCommandOutbox.EnqueueReleaseAsync(order.Id.Value, cancellationToken);
            if (order.PaymentAuthorizationId is { } authorizationId)
            {
                await unit.SagaCommandOutbox.EnqueueVoidAsync(order.Id.Value, authorizationId.Value, cancellationToken);
            }
        }
        else if (wasAwaitingReservation)
        {
            var cart = await unit.Carts.GetLockedByOrderAsync(order.Id.Value, cancellationToken);
            if (cart is not null)
            {
                cart.UnlockAll(order.Id);
                await unit.Carts.SaveAsync(cart, cancellationToken);
            }
        }

        await unit.Orders.SaveAsync(order, cancellationToken);
        await unit.CommitAsync(cancellationToken);
        return Result.Success<OrderView, DomainError>(mapper.Map(order));
    }
}
