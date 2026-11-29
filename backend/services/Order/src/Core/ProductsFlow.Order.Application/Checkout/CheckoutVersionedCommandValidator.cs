using FluentValidation;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Order.Application.Checkout;

/// <summary>
/// Синхронный валидатор строгой команды <see cref="CheckoutVersionedCommand"/>.
/// </summary>
public sealed class CheckoutVersionedCommandValidator : AbstractValidator<CheckoutVersionedCommand>
{
    /// <summary>
    /// Инициализирует правила проверки покупателя, UUID ключа идемпотентности, версии корзины, суммы и валюты.
    /// </summary>
    public CheckoutVersionedCommandValidator()
    {
        RuleFor(command => command)
            .Must(command => command.Actor is not null
                             && command.Actor.Id != Guid.Empty
                             && !string.IsNullOrWhiteSpace(command.IdempotencyKey)
                             && Guid.TryParse(command.IdempotencyKey.Trim(), out var keyUuid)
                             && keyUuid != Guid.Empty
                             && !string.IsNullOrWhiteSpace(command.BearerToken)
                             && !string.IsNullOrWhiteSpace(command.PaymentMethodToken)
                             && command.CartVersion != Guid.Empty
                             && command.ExpectedTotalKopecks > 0
                             && string.Equals(command.ExpectedCurrency?.Trim(), "RUB", StringComparison.OrdinalIgnoreCase))
            .WithDomainError(CheckoutErrors.InvalidCheckoutRequest());
    }
}
