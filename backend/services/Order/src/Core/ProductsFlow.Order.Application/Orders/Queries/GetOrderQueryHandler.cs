using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Authorization;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Orders.Queries;

/// <summary>
/// Возвращает представление заказа при наличии прав владельца либо роли администратора без блокировки строк.
/// При наличии <see cref="IOrderReadStore"/> выполняет чтение без write-транзакции (через read-replica).
/// </summary>
/// <param name="unitOfWorkFactory">Фабрика доступа к репозиторию заказов (fallback при отсутствии read-store).</param>
/// <param name="authorizer">Политика проверки прав доступа к заказу.</param>
/// <param name="mapper">Проектор агрегата заказа в <see cref="OrderView"/>.</param>
/// <param name="readStore">Опциональный read-only порт (read-replica без write-транзакции).</param>
public sealed class GetOrderQueryHandler(
    ICheckoutUnitOfWorkFactory unitOfWorkFactory,
    OrderAuthorizer authorizer,
    OrderViewMapper mapper,
    IOrderReadStore? readStore = null)
    : IQueryHandler<GetOrderQuery, OrderView>
{
    /// <inheritdoc />
    public async Task<Result<OrderView, DomainError>> Handle(
        GetOrderQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.Actor is null || query.Actor.Id == Guid.Empty)
        {
            return Result.Failure<OrderView, DomainError>(OrderApplicationErrors.InvalidActor());
        }

        var orderId = OrderId.Create(query.OrderId);
        if (orderId.IsFailure)
        {
            return Result.Failure<OrderView, DomainError>(orderId.Error);
        }

        ProductsFlow.Order.Domain.Aggregates.Order? order;
        if (readStore is not null)
        {
            order = await readStore.GetByIdAsync(orderId.Value.Value, cancellationToken);
        }
        else
        {
            await using var unit = await unitOfWorkFactory.BeginAsync(cancellationToken);
            order = await unit.Orders.GetByIdAsync(orderId.Value.Value, cancellationToken);
        }

        if (order is null)
        {
            return Result.Failure<OrderView, DomainError>(OrderApplicationErrors.OrderNotFound());
        }

        var authorized = authorizer.EnsureOwnerOrAdmin(query.Actor, order.UserId);
        if (authorized.IsFailure)
        {
            return Result.Failure<OrderView, DomainError>(authorized.Error);
        }

        return Result.Success<OrderView, DomainError>(mapper.Map(order));
    }
}
