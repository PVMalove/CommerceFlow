using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Application.ReadModels;
using ProductsFlow.Catalog.Application.ReadModels.Queries;

namespace ProductsFlow.Catalog.Api.Endpoints.Cards.ListProductCards;

/// <summary>
/// Параметры запроса кросс-сервисной витрины (<c>GET /api/v1/catalog/cards</c>), привязываемые через <c>[AsParameters]</c> на стеке.
/// </summary>
internal readonly record struct ListProductCardsRequest(
    [property: FromQuery(Name = "limit")] string? Limit,
    [property: FromQuery(Name = "category")]
    string? Category,
    [property: FromQuery(Name = "min_price")]
    string? MinPrice,
    [property: FromQuery(Name = "max_price")]
    string? MaxPrice,
    [property: FromQuery(Name = "only_in_stock")]
    bool? OnlyInStock,
    [property: FromQuery(Name = "sort")] string? Sort,
    [property: FromQuery(Name = "after")] string? After)
{
    public ListProductCardsQuery ToQuery() => new(
        Limit: Limit is null
            ? 20
            : int.TryParse(Limit, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLimit)
                ? parsedLimit
                : -1,
        Category: Category,
        MinPrice: MinPrice is null
            ? null
            : decimal.TryParse(MinPrice, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedMinPrice)
                ? parsedMinPrice
                : -1m,
        MaxPrice: MaxPrice is null
            ? null
            : decimal.TryParse(MaxPrice, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedMaxPrice)
                ? parsedMaxPrice
                : -1m,
        OnlyInStock: OnlyInStock ?? false,
        Sort: Sort switch
        {
            null or "newest" => CatalogProductCardSortOption.Newest,
            "price_asc" => CatalogProductCardSortOption.PriceAsc,
            "price_desc" => CatalogProductCardSortOption.PriceDesc,
            "popular" => CatalogProductCardSortOption.Popular,
            _ => (CatalogProductCardSortOption)(-1)
        },
        AfterCursor: After);
}
