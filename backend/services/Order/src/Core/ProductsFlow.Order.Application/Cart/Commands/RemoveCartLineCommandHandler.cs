using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Domain.Errors;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Cart.Commands;

/// <summary>
/// Удаляет свободную строку серверной корзины покупателя; заблокированная checkout строка возвращает конфликт.
/// </summary>
/// <param name="unitOfWorkFactory">Фабрика транзакций сервиса Order.</param>
public sealed class RemoveCartLineCommandHandler(ICheckoutUnitOfWorkFactory unitOfWorkFactory)
    : ICommandHandler<RemoveCartLineCommand>
{
    /// <inheritdoc />
    public async Task<UnitResult<DomainError>> Handle(
        RemoveCartLineCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.Actor is null || command.Actor.Id == Guid.Empty)
        {
            return UnitResult.Failure(OrderApplicationErrors.InvalidActor());
        }

        var lineId = CartLineId.Create(command.CartLineId);
        if (lineId.IsFailure)
        {
            return UnitResult.Failure(lineId.Error);
        }

        await using var unit = await unitOfWorkFactory.BeginAsync(cancellationToken);
        var cart = await unit.Carts.GetLockedForUserAsync(command.Actor.Id, cancellationToken);
        if (cart is null)
        {
            return UnitResult.Failure(CartErrors.LineNotFound());
        }

        var removed = cart.RemoveLine(lineId.Value);
        if (removed.IsFailure)
        {
            return removed;
        }

        await unit.Carts.SaveAsync(cart, cancellationToken);
        await unit.CommitAsync(cancellationToken);
        return UnitResult.Success<DomainError>();
    }
}
