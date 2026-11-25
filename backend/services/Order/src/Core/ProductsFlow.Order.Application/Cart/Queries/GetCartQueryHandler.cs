using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Domain.UnitOfWork;

namespace ProductsFlow.Order.Application.Cart.Queries;

/// <summary>
/// Возвращает текущее состояние корзины покупателя без создания пустой записи и без блокировки строк.
/// </summary>
/// <param name="unitOfWorkFactory">Фабрика доступа к репозиторию корзин.</param>
/// <param name="mapper">Проектор агрегата корзины в <see cref="CartView"/>.</param>
public sealed class GetCartQueryHandler(
    ICheckoutUnitOfWorkFactory unitOfWorkFactory,
    CartViewMapper mapper)
    : IQueryHandler<GetCartQuery, CartView>
{
    /// <inheritdoc />
    public async Task<Result<CartView, DomainError>> Handle(
        GetCartQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.Actor is null || query.Actor.Id == Guid.Empty)
        {
            return Result.Failure<CartView, DomainError>(OrderApplicationErrors.InvalidActor());
        }

        await using var unit = await unitOfWorkFactory.BeginAsync(cancellationToken);
        var cart = await unit.Carts.GetForUserAsync(query.Actor.Id, cancellationToken);
        return Result.Success<CartView, DomainError>(
            cart is null ? mapper.Empty(query.Actor.Id) : mapper.Map(cart));
    }
}
