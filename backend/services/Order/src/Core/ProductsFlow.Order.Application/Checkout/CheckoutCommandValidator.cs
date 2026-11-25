using FluentValidation;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Order.Application.Checkout;

/// <summary>
/// Синхронный валидатор команды <see cref="CheckoutCommand"/> (регистрируется как <c>Singleton</c> в DI).
/// </summary>
public sealed class CheckoutCommandValidator : AbstractValidator<CheckoutCommand>
{
    /// <summary>
    /// Инициализирует правила проверки покупателя, ключа идемпотентности и обязательных токенов.
    /// </summary>
    public CheckoutCommandValidator()
    {
        RuleFor(command => command)
            .Must(command => command.Actor is not null
                             && command.Actor.Id != Guid.Empty
                             && !string.IsNullOrWhiteSpace(command.IdempotencyKey)
                             && !string.IsNullOrWhiteSpace(command.BearerToken)
                             && !string.IsNullOrWhiteSpace(command.PaymentMethodToken))
            .WithDomainError(CheckoutErrors.InvalidCheckoutRequest());
    }
}
