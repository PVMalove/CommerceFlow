using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Sagas.Commands;

/// <summary>
/// Завершает заказ после подтверждённого списания PSP, порождает Kafka-ready доменное событие <c>OrderCompleted</c>
/// и атомарно фиксирует состояние заказа вместе с Transactional Outbox в PostgreSQL.
/// </summary>
/// <param name="unitOfWorkFactory">Фабрика транзакций сервиса Order.</param>
/// <param name="mapper">Проектор агрегата заказа в <see cref="OrderView"/>.</param>
/// <param name="clock">Часы для явной фиксации времени события <c>OrderCompleted</c>.</param>
public sealed class ApplyCaptureResultCommandHandler(
    ICheckoutUnitOfWorkFactory unitOfWorkFactory,
    OrderViewMapper mapper,
    TimeProvider clock)
    : ICommandHandler<ApplyCaptureResultCommand, OrderView>
{
    /// <inheritdoc />
    public async Task<Result<OrderView, DomainError>> Handle(
        ApplyCaptureResultCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var orderId = OrderId.Create(command.OrderId);
        if (orderId.IsFailure)
        {
            return Result.Failure<OrderView, DomainError>(orderId.Error);
        }

        var authorizationId = PaymentAuthorizationId.Create(command.PaymentAuthorizationId);
        if (authorizationId.IsFailure)
        {
            return Result.Failure<OrderView, DomainError>(authorizationId.Error);
        }

        if (command.CausationId == Guid.Empty)
        {
            return Result.Failure<OrderView, DomainError>(OrderApplicationErrors.InvalidCaptureResult());
        }

        await using var unit = await unitOfWorkFactory.BeginAsync(cancellationToken);
        var order = await unit.Orders.GetLockedByIdAsync(orderId.Value.Value, cancellationToken);
        if (order is null)
        {
            return Result.Failure<OrderView, DomainError>(OrderApplicationErrors.OrderNotFound());
        }

        if (order.ApplyCaptureResult(authorizationId.Value, command.CausationId, clock.GetUtcNow()))
        {
            await unit.Orders.SaveAsync(order, cancellationToken);
            await unit.CommitAsync(cancellationToken);
        }

        return Result.Success<OrderView, DomainError>(mapper.Map(order));
    }
}
