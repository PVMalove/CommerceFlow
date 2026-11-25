using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Cart.Commands;

/// <summary>
/// Добавляет товар в серверную корзину покупателя в рамках короткой транзакции PostgreSQL.
/// </summary>
/// <param name="unitOfWorkFactory">Фабрика транзакций сервиса Order.</param>
/// <param name="mapper">Проектор агрегата корзины в <see cref="CartView"/>.</param>
/// <param name="clock">Часы для явной фиксации времени добавления строки.</param>
public sealed class AddCartLineCommandHandler(
    ICheckoutUnitOfWorkFactory unitOfWorkFactory,
    CartViewMapper mapper,
    TimeProvider clock)
    : ICommandHandler<AddCartLineCommand, CartView>
{
    /// <inheritdoc />
    public async Task<Result<CartView, DomainError>> Handle(
        AddCartLineCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.Actor is null || command.Actor.Id == Guid.Empty)
        {
            return Result.Failure<CartView, DomainError>(OrderApplicationErrors.InvalidActor());
        }

        var productId = ProductId.Create(command.ProductId);
        if (productId.IsFailure)
        {
            return Result.Failure<CartView, DomainError>(productId.Error);
        }

        var quantity = LineQuantity.Create(command.Quantity);
        if (quantity.IsFailure)
        {
            return Result.Failure<CartView, DomainError>(quantity.Error);
        }

        await using var unit = await unitOfWorkFactory.BeginAsync(cancellationToken);
        var cart = await unit.Carts.GetOrCreateForUserAsync(command.Actor.Id, cancellationToken);
        var added = cart.AddLine(CartLineId.NewId(), productId.Value, quantity.Value, clock.GetUtcNow());
        if (added.IsFailure)
        {
            return Result.Failure<CartView, DomainError>(added.Error);
        }

        await unit.Carts.SaveAsync(cart, cancellationToken);
        await unit.CommitAsync(cancellationToken);
        return Result.Success<CartView, DomainError>(mapper.Map(cart));
    }
}
