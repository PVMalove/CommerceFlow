using FluentValidation;

namespace ProductsFlow.Order.Host.Api.Endpoints.Orders.Checkout;

/// <summary>
/// HTTP-валидатор контракта <see cref="CheckoutRequest"/> (<c>Singleton</c> через Scrutor).
/// </summary>
internal sealed class CheckoutRequestValidator : AbstractValidator<CheckoutRequest>
{
    public CheckoutRequestValidator()
    {
        RuleFor(request => request.PaymentMethodToken)
            .NotEmpty()
            .OverridePropertyName("payment_method_token")
            .WithMessage("Поле обязательно");
    }
}
