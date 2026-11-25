using FluentValidation;
using ProductsFlow.Kernel.Platform.Validation;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Sagas.Commands;

/// <summary>
/// Синхронный валидатор команды <see cref="ApplyAuthorizationResultCommand"/>.
/// </summary>
public sealed class ApplyAuthorizationResultCommandValidator : AbstractValidator<ApplyAuthorizationResultCommand>
{
    /// <summary>
    /// Инициализирует правила проверки <see cref="OrderId"/> и обязательности идентификатора авторизации при успехе.
    /// </summary>
    public ApplyAuthorizationResultCommandValidator()
    {
        RuleFor(command => command.OrderId).MustBeValueObject(OrderId.Create);
        RuleFor(command => command)
            .Must(command => command.Outcome != AuthorizationOutcome.Authorized
                             || (command.PaymentAuthorizationId.HasValue
                                 && command.PaymentAuthorizationId.Value != Guid.Empty))
            .WithDomainError(OrderApplicationErrors.InvalidAuthorizationResult());
    }
}
