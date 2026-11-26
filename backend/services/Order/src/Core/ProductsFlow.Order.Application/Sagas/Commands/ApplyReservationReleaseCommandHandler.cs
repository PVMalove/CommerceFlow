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
/// Обрабатывает освобождение или истечение складского резерва: завершает компенсацию заказа
/// и атомарно разблокирует либо возвращает строки заказа обратно в корзину покупателя.
/// </summary>
/// <param name="unitOfWorkFactory">Фабрика транзакций сервиса Order.</param>
/// <param name="mapper">Проектор агрегата заказа в <see cref="OrderView"/>.</param>
/// <param name="clock">Часы для явной фиксации времени возврата строк в корзину.</param>
public sealed class ApplyReservationReleaseCommandHandler(
    ICheckoutUnitOfWorkFactory unitOfWorkFactory,
    OrderViewMapper mapper,
    TimeProvider clock)
    : ICommandHandler<ApplyReservationReleaseCommand, OrderView>
{
    /// <inheritdoc />
    public async Task<Result<OrderView, DomainError>> Handle(
        ApplyReservationReleaseCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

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

        var outcome = order.ApplyReservationRelease(command.Reason);
        if (outcome == ReservationReleaseOutcome.Ignored)
        {
            return Result.Success<OrderView, DomainError>(mapper.Map(order));
        }

        if (outcome == ReservationReleaseOutcome.ExpiredLinesLocked)
        {
            var cart = await unit.Carts.GetLockedByOrderAsync(order.Id.Value, cancellationToken);
            if (cart is not null)
            {
                cart.UnlockAll(order.Id);
                await unit.Carts.SaveAsync(cart, cancellationToken);
            }
        }
        else if (outcome is ReservationReleaseOutcome.ExpiredLinesTaken
                 or ReservationReleaseOutcome.CompensationCompleted)
        {
            var cart = await unit.Carts.GetOrCreateForUserAsync(order.UserId.Value, cancellationToken);
            var hasLockedForOrder = cart.Lines.Any(line => line.LockedByOrderId == order.Id);
            if (hasLockedForOrder)
            {
                cart.UnlockAll(order.Id);
            }
            else
            {
                var returnReason = order.FailureReason ?? OrderFailureReason.ReservationExpired.Name;
                var returned = cart.ReturnOrderLines(order.Lines, returnReason, clock.GetUtcNow());
                if (returned.IsFailure)
                {
                    return Result.Failure<OrderView, DomainError>(returned.Error);
                }
            }

            await unit.Carts.SaveAsync(cart, cancellationToken);
        }

        await unit.Orders.SaveAsync(order, cancellationToken);
        await unit.CommitAsync(cancellationToken);
        return Result.Success<OrderView, DomainError>(mapper.Map(order));
    }
}
