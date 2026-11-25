using FluentValidation;
using ProductsFlow.Kernel.Platform.Validation;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Cart.Commands;

/// <summary>
/// Синхронный валидатор команды <see cref="RemoveCartLineCommand"/>.
/// </summary>
public sealed class RemoveCartLineCommandValidator : AbstractValidator<RemoveCartLineCommand>
{
    /// <summary>
    /// Инициализирует правила проверки покупателя и <see cref="CartLineId"/>.
    /// </summary>
    public RemoveCartLineCommandValidator()
    {
        RuleFor(command => command.Actor)
            .Must(actor => actor is not null && actor.Id != Guid.Empty)
            .WithDomainError(OrderApplicationErrors.InvalidActor());

        RuleFor(command => command.CartLineId).MustBeValueObject(CartLineId.Create);
    }
}
