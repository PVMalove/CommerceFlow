using FluentValidation;
using ProductsFlow.Catalog.Api.Filters;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.ListProducts;

/// <summary>
/// FluentValidation-валидатор HTTP query-параметров <see cref="ListProductsRequest"/> (<c>Singleton</c> через Scrutor).
/// </summary>
internal sealed class ListProductsRequestValidator : AbstractValidator<ListProductsRequest>
{
    public ListProductsRequestValidator()
    {
        RuleFor(request => request.Limit)
            .MustBeValidOptionalLimit()
            .OverridePropertyName("limit");

        RuleFor(request => request.Sort)
            .Must(static raw => raw is null or "newest" or "price_asc" or "price_desc")
            .OverridePropertyName("sort")
            .WithMessage("Неизвестный порядок сортировки");

        RuleFor(request => request.MinPrice)
            .MustBeValidOptionalPrice()
            .OverridePropertyName("min_price");

        RuleFor(request => request.MaxPrice)
            .MustBeValidOptionalPrice()
            .OverridePropertyName("max_price");
    }
}
