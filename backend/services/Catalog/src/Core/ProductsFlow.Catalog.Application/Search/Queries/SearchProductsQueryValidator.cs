using FluentValidation;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Catalog.Application.Search.Queries;

/// <summary>
/// Валидатор FluentValidation для <see cref="SearchProductsQuery"/>: проверяет лимит страницы, сортировку и диапазон цен.
/// </summary>
public sealed class SearchProductsQueryValidator : AbstractValidator<SearchProductsQuery>
{
    /// <summary>
    /// Инициализирует правила валидации поискового запроса.
    /// </summary>
    public SearchProductsQueryValidator()
    {
        RuleFor(query => query.Limit)
            .InclusiveBetween(1, 100)
            .WithDomainError(CatalogApplicationErrors.InvalidLimit());

        RuleFor(query => query.Sort)
            .Must(sort => !sort.HasValue || Enum.IsDefined(sort.Value))
            .WithDomainError(CatalogApplicationErrors.InvalidSearchCursor());

        RuleFor(query => query)
            .Must(query => (!query.MinPrice.HasValue || query.MinPrice.Value >= 0m)
                           && (!query.MaxPrice.HasValue || query.MaxPrice.Value >= 0m)
                           && (!query.MinPrice.HasValue || !query.MaxPrice.HasValue ||
                               query.MinPrice.Value <= query.MaxPrice.Value))
            .WithDomainError(CatalogApplicationErrors.InvalidPriceRange());
    }
}
