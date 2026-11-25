using FluentValidation;
using ProductsFlow.Kernel.Platform.Validation;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Cart.Commands;

/// <summary>
/// Синхронный валидатор команды <see cref="UpdateCartLineQuantityCommand"/>.
/// </summary>
public sealed class UpdateCartLineQuantityCommandValidator : AbstractValidator<UpdateCartLineQuantityCommand>
{
    /// <summary>
    /// Инициализирует правила проверки покупателя, <see cref="CartLineId"/> и <see cref="LineQuantity"/>.
    /// </summary>
    public UpdateCartLineQuantityCommandValidator()
    {
        RuleFor(command => command.Actor)
            .Must(actor => actor is not null && actor.Id != Guid.Empty)
            .WithDomainError(OrderApplicationErrors.InvalidActor());

        RuleFor(command => command.CartLineId).MustBeValueObject(CartLineId.Create);
        RuleFor(command => command.Quantity).MustBeValueObject(LineQuantity.Create);
    }
}
