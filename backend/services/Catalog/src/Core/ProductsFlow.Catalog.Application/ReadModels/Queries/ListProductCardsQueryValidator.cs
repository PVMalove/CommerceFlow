using FluentValidation;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Catalog.Application.ReadModels.Queries;

/// <summary>
/// Валидатор FluentValidation для <see cref="ListProductCardsQuery"/>.
/// </summary>
public sealed class ListProductCardsQueryValidator : AbstractValidator<ListProductCardsQuery>
{
    /// <summary>
    /// Инициализирует правила валидации запроса кросс-сервисных карточек Read-Model БД.
    /// </summary>
    public ListProductCardsQueryValidator()
    {
        RuleFor(query => query.Limit)
            .InclusiveBetween(1, 100)
            .WithDomainError(CatalogApplicationErrors.InvalidLimit());

        RuleFor(query => query.Sort)
            .IsInEnum()
            .WithDomainError(CatalogApplicationErrors.InvalidListCursor());

        RuleFor(query => query)
            .Must(query => (!query.MinPrice.HasValue || query.MinPrice.Value >= 0m)
                           && (!query.MaxPrice.HasValue || query.MaxPrice.Value >= 0m)
                           && (!query.MinPrice.HasValue || !query.MaxPrice.HasValue ||
                               query.MinPrice.Value <= query.MaxPrice.Value))
            .WithDomainError(CatalogApplicationErrors.InvalidPriceRange());
    }
}
