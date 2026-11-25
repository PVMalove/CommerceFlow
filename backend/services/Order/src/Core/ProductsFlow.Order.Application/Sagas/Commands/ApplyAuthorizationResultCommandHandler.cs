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
/// Применяет исход платёжной авторизации PSP к заказу, ставит в outbox выделение склада, освобождение резерва
/// либо компенсационный <c>void</c> при поздней авторизации отменённого/истёкшего заказа.
/// </summary>
/// <param name="unitOfWorkFactory">Фабрика транзакций сервиса Order.</param>
/// <param name="mapper">Проектор агрегата заказа в <see cref="OrderView"/>.</param>
public sealed class ApplyAuthorizationResultCommandHandler(
    ICheckoutUnitOfWorkFactory unitOfWorkFactory,
    OrderViewMapper mapper)
    : ICommandHandler<ApplyAuthorizationResultCommand, OrderView>
{
    /// <inheritdoc />
    public async Task<Result<OrderView, DomainError>> Handle(
        ApplyAuthorizationResultCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var orderId = OrderId.Create(command.OrderId);
        if (orderId.IsFailure)
        {
            return Result.Failure<OrderView, DomainError>(orderId.Error);
        }

        PaymentAuthorizationId authorizationId = default;
        if (command.PaymentAuthorizationId is { } rawAuthId && rawAuthId != Guid.Empty)
        {
            authorizationId = PaymentAuthorizationId.Create(rawAuthId).Value;
        }

        if (command.Outcome == AuthorizationOutcome.Authorized && authorizationId.IsEmpty)
        {
            return Result.Failure<OrderView, DomainError>(OrderApplicationErrors.InvalidAuthorizationResult());
        }

        await using var unit = await unitOfWorkFactory.BeginAsync(cancellationToken);
        var order = await unit.Orders.GetLockedByIdAsync(orderId.Value.Value, cancellationToken);
        if (order is null)
        {
            return Result.Failure<OrderView, DomainError>(OrderApplicationErrors.OrderNotFound());
        }

        if (order.ApplyAuthorizationResult(command.Outcome, authorizationId))
        {
            if (order.Step == SagaStep.AwaitingAllocation)
            {
                await unit.SagaCommandOutbox.EnqueueAllocationAsync(order.Id.Value, cancellationToken);
            }
            else if (order.Step == SagaStep.Compensating)
            {
                await unit.SagaCommandOutbox.EnqueueReleaseAsync(order.Id.Value, cancellationToken);
            }

            await unit.Orders.SaveAsync(order, cancellationToken);
            await unit.CommitAsync(cancellationToken);
            return Result.Success<OrderView, DomainError>(mapper.Map(order));
        }

        if (command.Outcome == AuthorizationOutcome.Authorized
            && !authorizationId.IsEmpty
            && order.RecordLateAuthorization(authorizationId))
        {
            await unit.SagaCommandOutbox.EnqueueVoidAsync(order.Id.Value, authorizationId.Value, cancellationToken);
            await unit.Orders.SaveAsync(order, cancellationToken);
            await unit.CommitAsync(cancellationToken);
        }

        return Result.Success<OrderView, DomainError>(mapper.Map(order));
    }
}
