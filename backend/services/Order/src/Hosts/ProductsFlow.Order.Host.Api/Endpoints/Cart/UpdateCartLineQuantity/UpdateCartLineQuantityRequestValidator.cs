using FluentValidation;

namespace ProductsFlow.Order.Host.Api.Endpoints.Cart.UpdateCartLineQuantity;

/// <summary>
/// HTTP-валидатор контракта <see cref="UpdateCartLineQuantityRequest"/> (<c>Singleton</c> через Scrutor).
/// </summary>
internal sealed class UpdateCartLineQuantityRequestValidator : AbstractValidator<UpdateCartLineQuantityRequest>
{
    public UpdateCartLineQuantityRequestValidator()
    {
        RuleFor(request => request.Quantity)
            .NotNull()
            .OverridePropertyName("quantity")
            .WithMessage("Поле обязательно");
    }
}
