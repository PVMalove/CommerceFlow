using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Sagas.Commands;

/// <summary>
/// Подтверждает выделение товаров на складе, переводит заказ через точку невозврата в <c>AwaitingCapture</c>
/// и атомарно ставит команду списания PSP (<c>payment.capture.v1</c>) в outbox.
/// </summary>
/// <param name="unitOfWorkFactory">Фабрика транзакций сервиса Order.</param>
/// <param name="mapper">Проектор агрегата заказа в <see cref="OrderView"/>.</param>
public sealed class ApplyAllocationResultCommandHandler(
    ICheckoutUnitOfWorkFactory unitOfWorkFactory,
    OrderViewMapper mapper)
    : ICommandHandler<ApplyAllocationResultCommand, OrderView>
{
    /// <inheritdoc />
    public async Task<Result<OrderView, DomainError>> Handle(
        ApplyAllocationResultCommand command,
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

        if (order.ApplyAllocationResult())
        {
            if (order.PaymentAuthorizationId is { } authorizationId)
            {
                await unit.SagaCommandOutbox.EnqueueCaptureAsync(order.Id.Value, authorizationId.Value,
                    cancellationToken);
            }

            await unit.Orders.SaveAsync(order, cancellationToken);
            await unit.CommitAsync(cancellationToken);
        }

        return Result.Success<OrderView, DomainError>(mapper.Map(order));
    }
}
