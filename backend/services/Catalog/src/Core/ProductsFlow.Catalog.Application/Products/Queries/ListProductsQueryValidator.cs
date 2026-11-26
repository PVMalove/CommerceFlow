using FluentValidation;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Catalog.Application.Products.Queries;

/// <summary>
/// Валидатор FluentValidation для <see cref="ListProductsQuery"/> (выполняется в <c>ValidationQueryHandlerDecorator</c> до БД).
/// </summary>
public sealed class ListProductsQueryValidator : AbstractValidator<ListProductsQuery>
{
    /// <summary>
    /// Инициализирует правила проверки курсоров, размера страницы и диапазона цен.
    /// </summary>
    public ListProductsQueryValidator()
    {
        RuleFor(query => query)
            .Must(query => query.After is null || query.Before is null)
            .WithDomainError(CatalogApplicationErrors.ListCursorConflict());

        RuleFor(query => query.Limit)
            .InclusiveBetween(1, 100)
            .WithDomainError(CatalogApplicationErrors.InvalidLimit());

        RuleFor(query => query.Sort)
            .IsInEnum()
            .WithDomainError(CatalogApplicationErrors.InvalidSort());

        RuleFor(query => query)
            .Must(query => (!query.MinPrice.HasValue || query.MinPrice.Value >= 0m)
                           && (!query.MaxPrice.HasValue || query.MaxPrice.Value >= 0m)
                           && (!query.MinPrice.HasValue || !query.MaxPrice.HasValue ||
                               query.MinPrice.Value <= query.MaxPrice.Value))
            .WithDomainError(CatalogApplicationErrors.InvalidPriceRange());
    }
}
