using FluentValidation;
using ProductsFlow.Kernel.Platform.Validation;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Sagas.Commands;

/// <summary>
/// Синхронный валидатор команды <see cref="ApplyAllocationResultCommand"/>.
/// </summary>
public sealed class ApplyAllocationResultCommandValidator : AbstractValidator<ApplyAllocationResultCommand>
{
    /// <summary>
    /// Инициализирует правило проверки <see cref="OrderId"/>.
    /// </summary>
    public ApplyAllocationResultCommandValidator()
    {
        RuleFor(command => command.OrderId).MustBeValueObject(OrderId.Create);
    }
}
