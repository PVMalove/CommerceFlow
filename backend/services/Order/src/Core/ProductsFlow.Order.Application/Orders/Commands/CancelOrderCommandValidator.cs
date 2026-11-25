using FluentValidation;
using ProductsFlow.Kernel.Platform.Validation;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Orders.Commands;

/// <summary>
/// Синхронный валидатор команды <see cref="CancelOrderCommand"/>.
/// </summary>
public sealed class CancelOrderCommandValidator : AbstractValidator<CancelOrderCommand>
{
    /// <summary>
    /// Инициализирует правила проверки субъекта запроса и <see cref="OrderId"/>.
    /// </summary>
    public CancelOrderCommandValidator()
    {
        RuleFor(command => command.Actor)
            .Must(actor => actor is not null && actor.Id != Guid.Empty)
            .WithDomainError(OrderApplicationErrors.InvalidActor());

        RuleFor(command => command.OrderId).MustBeValueObject(OrderId.Create);
    }
}
