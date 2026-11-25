using FluentValidation;
using ProductsFlow.Kernel.Platform.Validation;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Sagas.Commands;

/// <summary>
/// Синхронный валидатор команды <see cref="ApplyCaptureResultCommand"/>.
/// </summary>
public sealed class ApplyCaptureResultCommandValidator : AbstractValidator<ApplyCaptureResultCommand>
{
    /// <summary>
    /// Инициализирует правила проверки <see cref="OrderId"/>, <see cref="PaymentAuthorizationId"/> и <c>CausationId</c>.
    /// </summary>
    public ApplyCaptureResultCommandValidator()
    {
        RuleFor(command => command.OrderId).MustBeValueObject(OrderId.Create);
        RuleFor(command => command.PaymentAuthorizationId).MustBeValueObject(PaymentAuthorizationId.Create);
        RuleFor(command => command.CausationId)
            .NotEmpty()
            .WithDomainError(OrderApplicationErrors.InvalidCaptureResult());
    }
}
