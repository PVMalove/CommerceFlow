using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Application.Search.Queries;

namespace ProductsFlow.Catalog.Api.Endpoints.Search.SearchProducts;

/// <summary>
/// Параметры полнотекстового поиска (<c>GET /api/v1/products/search</c>), привязываемые через <c>[AsParameters]</c> на стеке.
/// </summary>
internal readonly record struct SearchProductsRequest(
    [property: FromQuery(Name = "q")] string? Query,
    [property: FromQuery(Name = "category")]
    string? Category,
    [property: FromQuery(Name = "min_price")]
    string? MinPrice,
    [property: FromQuery(Name = "max_price")]
    string? MaxPrice,
    [property: FromQuery(Name = "sort")] string? Sort,
    [property: FromQuery(Name = "limit")] string? Limit,
    [property: FromQuery(Name = "cursor")] string? Cursor)
{
    public SearchProductsQuery ToQuery() => new(
        Query: Query,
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
        Sort: Sort switch
        {
            null or "" => null,
            "relevance" => SearchSortOption.Relevance,
            "newest" => SearchSortOption.Newest,
            "price_asc" => SearchSortOption.PriceAsc,
            "price_desc" => SearchSortOption.PriceDesc,
            _ => (SearchSortOption)(-1)
        },
        Limit: Limit is null
            ? 20
            : int.TryParse(Limit, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLimit)
                ? parsedLimit
                : -1,
        Cursor: Cursor);
}
