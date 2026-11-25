using FluentValidation;
using ProductsFlow.Kernel.Platform.Validation;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Sagas.Commands;

/// <summary>
/// Синхронный валидатор команды <see cref="ApplyReservationResultCommand"/>.
/// </summary>
public sealed class ApplyReservationResultCommandValidator : AbstractValidator<ApplyReservationResultCommand>
{
    /// <summary>
    /// Инициализирует правила проверки <see cref="OrderId"/> и набора подтверждённых товаров.
    /// </summary>
    public ApplyReservationResultCommandValidator()
    {
        RuleFor(command => command.OrderId).MustBeValueObject(OrderId.Create);
        RuleFor(command => command.ConfirmedProductIds)
            .Must(ids => ids is not null && ids.All(id => id != Guid.Empty))
            .WithDomainError(OrderApplicationErrors.InvalidReservationResult());
    }
}
