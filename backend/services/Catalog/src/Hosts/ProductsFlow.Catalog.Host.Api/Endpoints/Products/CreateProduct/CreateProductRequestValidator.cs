using FluentValidation;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.CreateProduct;

/// <summary>
/// FluentValidation-валидатор HTTP-контракта <see cref="CreateProductRequest"/> (<c>Singleton</c> через Scrutor).
/// Проверяет только наличие обязательных JSON-полей (<c>422</c>); доменные инварианты длины/цены проверяет <c>CreateProductCommandValidator</c> в Application.
/// </summary>
internal sealed class CreateProductRequestValidator : AbstractValidator<CreateProductRequest>
{
    public CreateProductRequestValidator()
    {
        RuleFor(request => request.Name)
            .NotNull()
            .OverridePropertyName("name")
            .WithMessage("Поле обязательно");

        RuleFor(request => request.Category)
            .NotNull()
            .OverridePropertyName("category")
            .WithMessage("Поле обязательно");

        RuleFor(request => request.Description)
            .NotNull()
            .OverridePropertyName("description")
            .WithMessage("Ожидается строка");

        RuleFor(request => request.Price)
            .NotNull()
            .OverridePropertyName("price")
            .WithMessage("Ожидается конечная цена");
    }
}
