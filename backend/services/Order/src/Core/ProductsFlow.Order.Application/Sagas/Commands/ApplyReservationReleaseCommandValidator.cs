using FluentValidation;
using ProductsFlow.Kernel.Platform.Validation;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Sagas.Commands;

/// <summary>
/// Синхронный валидатор команды <see cref="ApplyReservationReleaseCommand"/>.
/// </summary>
public sealed class ApplyReservationReleaseCommandValidator : AbstractValidator<ApplyReservationReleaseCommand>
{
    /// <summary>
    /// Инициализирует правило проверки <see cref="OrderId"/>.
    /// </summary>
    public ApplyReservationReleaseCommandValidator()
    {
        RuleFor(command => command.OrderId).MustBeValueObject(OrderId.Create);
    }
}
