using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Domain.Errors;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Cart.Commands;

/// <summary>
/// Изменяет количество единиц товара в свободной строке серверной корзины покупателя.
/// </summary>
/// <param name="unitOfWorkFactory">Фабрика транзакций сервиса Order.</param>
/// <param name="mapper">Проектор агрегата корзины в <see cref="CartView"/>.</param>
public sealed class UpdateCartLineQuantityCommandHandler(
    ICheckoutUnitOfWorkFactory unitOfWorkFactory,
    CartViewMapper mapper)
    : ICommandHandler<UpdateCartLineQuantityCommand, CartView>
{
    /// <inheritdoc />
    public async Task<Result<CartView, DomainError>> Handle(
        UpdateCartLineQuantityCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.Actor is null || command.Actor.Id == Guid.Empty)
        {
            return Result.Failure<CartView, DomainError>(OrderApplicationErrors.InvalidActor());
        }

        var lineId = CartLineId.Create(command.CartLineId);
        if (lineId.IsFailure)
        {
            return Result.Failure<CartView, DomainError>(lineId.Error);
        }

        var quantity = LineQuantity.Create(command.Quantity);
        if (quantity.IsFailure)
        {
            return Result.Failure<CartView, DomainError>(quantity.Error);
        }

        await using var unit = await unitOfWorkFactory.BeginAsync(cancellationToken);
        var cart = await unit.Carts.GetLockedForUserAsync(command.Actor.Id, cancellationToken);
        if (cart is null)
        {
            return Result.Failure<CartView, DomainError>(CartErrors.LineNotFound());
        }

        var updated = cart.UpdateLineQuantity(lineId.Value, quantity.Value);
        if (updated.IsFailure)
        {
            return Result.Failure<CartView, DomainError>(updated.Error);
        }

        await unit.Carts.SaveAsync(cart, cancellationToken);
        await unit.CommitAsync(cancellationToken);
        return Result.Success<CartView, DomainError>(mapper.Map(cart));
    }
}
