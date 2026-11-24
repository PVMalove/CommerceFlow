using FluentValidation;
using ProductsFlow.Catalog.Api.Filters;

namespace ProductsFlow.Catalog.Api.Endpoints.Search.SearchProducts;

/// <summary>
/// FluentValidation-валидатор HTTP query-параметров поиска <see cref="SearchProductsRequest"/> (<c>Singleton</c> через Scrutor).
/// </summary>
internal sealed class SearchProductsRequestValidator : AbstractValidator<SearchProductsRequest>
{
    public SearchProductsRequestValidator()
    {
        RuleFor(request => request.Limit)
            .MustBeValidOptionalLimit()
            .OverridePropertyName("limit");

        RuleFor(request => request.Sort)
            .Must(static raw => raw is null or "" or "relevance" or "newest" or "price_asc" or "price_desc")
            .OverridePropertyName("sort")
            .WithMessage("Неизвестный порядок сортировки поиска");

        RuleFor(request => request.MinPrice)
            .MustBeValidOptionalPrice()
            .OverridePropertyName("min_price");

        RuleFor(request => request.MaxPrice)
            .MustBeValidOptionalPrice()
            .OverridePropertyName("max_price");
    }
}
