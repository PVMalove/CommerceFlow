using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Checkout;

/// <summary>
/// Читает зафиксированную привязку ключа идемпотентности к заказу и возвращает актуальный <see cref="OrderView"/>
/// (работает как в 7-дневном окне повтора POST, так и после компактизации отпечатка, без вызовов Catalog/Payment).
/// </summary>
/// <param name="unitOfWorkFactory">Фабрика доступа к хранилищу ключей и заказов Order.</param>
/// <param name="mapper">Проектор агрегата заказа в <see cref="OrderView"/>.</param>
public sealed class GetCheckoutResultQueryHandler(
    ICheckoutUnitOfWorkFactory unitOfWorkFactory,
    OrderViewMapper mapper)
    : IQueryHandler<GetCheckoutResultQuery, OrderView>
{
    /// <inheritdoc />
    public async Task<Result<OrderView, DomainError>> Handle(
        GetCheckoutResultQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.Actor is null
            || query.Actor.Id == Guid.Empty
            || string.IsNullOrWhiteSpace(query.IdempotencyKey)
            || !Guid.TryParse(query.IdempotencyKey.Trim(), out var keyUuid)
            || keyUuid == Guid.Empty)
        {
            return Result.Failure<OrderView, DomainError>(CheckoutErrors.InvalidCheckoutRequest());
        }

        await using var unit = await unitOfWorkFactory.BeginAsync(cancellationToken);
        IdempotencyKeyRecord? record = await unit.IdempotencyKeys.GetByUuidAsync(query.Actor.Id, keyUuid, cancellationToken)
            ?? await unit.IdempotencyKeys.GetAsync(query.Actor.Id, query.IdempotencyKey.Trim(), cancellationToken);

        if (record is null)
        {
            return Result.Failure<OrderView, DomainError>(CheckoutErrors.CheckoutResultUnknown());
        }

        if (!string.IsNullOrWhiteSpace(query.TenantId)
            && !string.Equals(record.TenantId, query.TenantId, StringComparison.Ordinal))
        {
            return Result.Failure<OrderView, DomainError>(CheckoutErrors.CheckoutResultUnknown());
        }

        var order = await unit.Orders.GetByIdAsync(record.OrderId, cancellationToken);
        if (order is null || order.UserId.Value != query.Actor.Id)
        {
            return Result.Failure<OrderView, DomainError>(CheckoutErrors.CheckoutResultUnknown());
        }

        return Result.Success<OrderView, DomainError>(mapper.Map(order));
    }
}
