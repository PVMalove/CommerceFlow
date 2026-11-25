using FluentValidation;

namespace ProductsFlow.Order.Host.Api.Endpoints.Cart.AddCartLine;

/// <summary>
/// HTTP-валидатор контракта <see cref="AddCartLineRequest"/> (<c>Singleton</c> через Scrutor).
/// Проверяет только наличие обязательных полей JSON (<c>422</c>); доменные инварианты проверяет <c>AddCartLineCommandValidator</c>.
/// </summary>
internal sealed class AddCartLineRequestValidator : AbstractValidator<AddCartLineRequest>
{
    public AddCartLineRequestValidator()
    {
        RuleFor(request => request.ProductId)
            .NotNull()
            .OverridePropertyName("product_id")
            .WithMessage("Поле обязательно");

        RuleFor(request => request.Quantity)
            .NotNull()
            .OverridePropertyName("quantity")
            .WithMessage("Поле обязательно");
    }
}
