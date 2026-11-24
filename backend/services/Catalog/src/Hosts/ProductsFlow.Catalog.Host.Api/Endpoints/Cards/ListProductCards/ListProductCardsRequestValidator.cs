using FluentValidation;
using ProductsFlow.Catalog.Api.Filters;

namespace ProductsFlow.Catalog.Api.Endpoints.Cards.ListProductCards;

/// <summary>
/// FluentValidation-валидатор HTTP query-параметров кросс-сервисной витрины <see cref="ListProductCardsRequest"/> (<c>Singleton</c> через Scrutor).
/// </summary>
internal sealed class ListProductCardsRequestValidator : AbstractValidator<ListProductCardsRequest>
{
    public ListProductCardsRequestValidator()
    {
        RuleFor(request => request.Limit)
            .MustBeValidOptionalLimit()
            .OverridePropertyName("limit");

        RuleFor(request => request.Sort)
            .Must(static raw => raw is null or "newest" or "price_asc" or "price_desc" or "popular")
            .OverridePropertyName("sort")
            .WithMessage("Неизвестный порядок сортировки витрины");

        RuleFor(request => request.OnlyInStock)
            .MustBeValidOptionalBoolean()
            .OverridePropertyName("only_in_stock");

        RuleFor(request => request.MinPrice)
            .MustBeValidOptionalPrice()
            .OverridePropertyName("min_price");

        RuleFor(request => request.MaxPrice)
            .MustBeValidOptionalPrice()
            .OverridePropertyName("max_price");
    }
}
