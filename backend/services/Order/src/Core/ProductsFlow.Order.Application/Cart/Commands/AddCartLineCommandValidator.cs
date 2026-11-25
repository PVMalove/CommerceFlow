using FluentValidation;
using ProductsFlow.Kernel.Platform.Validation;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Cart.Commands;

/// <summary>
/// Синхронный валидатор команды <see cref="AddCartLineCommand"/>, делегирующий инварианты доменным Value Objects.
/// </summary>
public sealed class AddCartLineCommandValidator : AbstractValidator<AddCartLineCommand>
{
    /// <summary>
    /// Инициализирует правила проверки покупателя, <see cref="ProductId"/> и <see cref="LineQuantity"/>.
    /// </summary>
    public AddCartLineCommandValidator()
    {
        RuleFor(command => command.Actor)
            .Must(actor => actor is not null && actor.Id != Guid.Empty)
            .WithDomainError(OrderApplicationErrors.InvalidActor());

        RuleFor(command => command.ProductId).MustBeValueObject(ProductId.Create);
        RuleFor(command => command.Quantity).MustBeValueObject(LineQuantity.Create);
    }
}
