using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Sagas.Commands;

/// <summary>
/// Применяет результат складского резервирования к агрегатам <c>Order</c> и <c>Cart</c> в одной транзакции PostgreSQL;
/// при повторном или устаревшем сообщении саги ведёт себя идемпотентно.
/// </summary>
/// <param name="unitOfWorkFactory">Фабрика транзакций сервиса Order.</param>
/// <param name="mapper">Проектор агрегата заказа в <see cref="OrderView"/>.</param>
public sealed class ApplyReservationResultCommandHandler(
    ICheckoutUnitOfWorkFactory unitOfWorkFactory,
    OrderViewMapper mapper)
    : ICommandHandler<ApplyReservationResultCommand, OrderView>
{
    /// <inheritdoc />
    public async Task<Result<OrderView, DomainError>> Handle(
        ApplyReservationResultCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var orderId = OrderId.Create(command.OrderId);
        if (orderId.IsFailure)
        {
            return Result.Failure<OrderView, DomainError>(orderId.Error);
        }

        if (command.ConfirmedProductIds is null)
        {
            return Result.Failure<OrderView, DomainError>(OrderApplicationErrors.InvalidReservationResult());
        }

        var confirmed = new HashSet<ProductId>(command.ConfirmedProductIds.Count);
        foreach (var rawId in command.ConfirmedProductIds)
        {
            var productId = ProductId.Create(rawId);
            if (productId.IsFailure)
            {
                return Result.Failure<OrderView, DomainError>(OrderApplicationErrors.InvalidReservationResult());
            }

            confirmed.Add(productId.Value);
        }

        await using var unit = await unitOfWorkFactory.BeginAsync(cancellationToken);
        var order = await unit.Orders.GetLockedByIdAsync(orderId.Value.Value, cancellationToken);
        if (order is null)
        {
            return Result.Failure<OrderView, DomainError>(OrderApplicationErrors.OrderNotFound());
        }

        if (!order.ApplyReservationResult(confirmed))
        {
            return Result.Success<OrderView, DomainError>(mapper.Map(order));
        }

        var cart = await unit.Carts.GetLockedByOrderAsync(order.Id.Value, cancellationToken);
        if (cart is not null)
        {
            if (order.Step == SagaStep.AwaitingAuthorization)
            {
                cart.ResolvePartialReservation(order.Id, confirmed);
            }
            else
            {
                cart.UnlockAll(order.Id);
            }

            await unit.Carts.SaveAsync(cart, cancellationToken);
        }

        if (order.Step == SagaStep.Compensating)
        {
            await unit.SagaCommandOutbox.EnqueueReleaseAsync(order.Id.Value, cancellationToken);
        }

        await unit.Orders.SaveAsync(order, cancellationToken);
        await unit.CommitAsync(cancellationToken);
        return Result.Success<OrderView, DomainError>(mapper.Map(order));
    }
}
