using CSharpFunctionalExtensions;
using FluentValidation;
using ProductsFlow.Inventory.Application.Abstractions;
using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Inventory.Application.Queries;

/// <summary>
/// CQRS-запрос чтения проекции остатка товара из MongoDB Read-Model БД.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
public sealed record GetInventoryStockQuery(Guid ProductId) : IQuery<InventoryStockReadView>;

/// <summary>
/// <c>Singleton</c>-валидатор запроса <see cref="GetInventoryStockQuery"/>.
/// </summary>
public sealed class GetInventoryStockQueryValidator : AbstractValidator<GetInventoryStockQuery>
{
    /// <summary>
    /// Проверяет идентификатор товара через <see cref="ProductId.Create"/>.
    /// </summary>
    public GetInventoryStockQueryValidator()
    {
        RuleFor(x => x.ProductId).MustBeValueObject(ProductId.Create);
    }
}

/// <summary>
/// Обработчик чтения проекции остатка товара из <see cref="IInventoryReadModelReader"/> (0 обращений к Write DB).
/// </summary>
/// <param name="reader">Узкий ISP-читатель MongoDB Read-Model БД.</param>
public sealed class GetInventoryStockQueryHandler(IInventoryReadModelReader reader)
    : IQueryHandler<GetInventoryStockQuery, InventoryStockReadView>
{
    /// <inheritdoc />
    public async Task<Result<InventoryStockReadView, DomainError>> Handle(
        GetInventoryStockQuery query,
        CancellationToken cancellationToken)
    {
        var view = await reader.GetStockByProductIdAsync(query.ProductId, cancellationToken);
        return view is null
            ? Result.Failure<InventoryStockReadView, DomainError>(InventoryErrors.InventoryNotFound())
            : Result.Success<InventoryStockReadView, DomainError>(view);
    }
}

/// <summary>
/// CQRS-запрос чтения карточки резерва заказа из MongoDB Read-Model БД.
/// </summary>
/// <param name="OrderId">Идентификатор заказа.</param>
public sealed record GetReservationByOrderQuery(Guid OrderId) : IQuery<InventoryReservationReadView>;

/// <summary>
/// <c>Singleton</c>-валидатор запроса <see cref="GetReservationByOrderQuery"/>.
/// </summary>
public sealed class GetReservationByOrderQueryValidator : AbstractValidator<GetReservationByOrderQuery>
{
    /// <summary>
    /// Проверяет идентификатор заказа через <see cref="OrderId.Create"/>.
    /// </summary>
    public GetReservationByOrderQueryValidator()
    {
        RuleFor(x => x.OrderId).MustBeValueObject(OrderId.Create);
    }
}

/// <summary>
/// Обработчик чтения карточки резерва заказа из <see cref="IInventoryReadModelReader"/>.
/// </summary>
/// <param name="reader">Узкий ISP-читатель MongoDB Read-Model БД.</param>
public sealed class GetReservationByOrderQueryHandler(IInventoryReadModelReader reader)
    : IQueryHandler<GetReservationByOrderQuery, InventoryReservationReadView>
{
    /// <inheritdoc />
    public async Task<Result<InventoryReservationReadView, DomainError>> Handle(
        GetReservationByOrderQuery query,
        CancellationToken cancellationToken)
    {
        var view = await reader.GetReservationByOrderIdAsync(query.OrderId, cancellationToken);
        return view is null
            ? Result.Failure<InventoryReservationReadView, DomainError>(
                DomainError.NotFound("reservation_not_found", "Резерв заказа не найден"))
            : Result.Success<InventoryReservationReadView, DomainError>(view);
    }
}
