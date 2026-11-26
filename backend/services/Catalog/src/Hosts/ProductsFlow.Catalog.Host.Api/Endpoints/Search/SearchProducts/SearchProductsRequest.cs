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
        MinPrice: MinPrice is null ? null : decimal.Parse(MinPrice, NumberStyles.Number, CultureInfo.InvariantCulture),
        MaxPrice: MaxPrice is null ? null : decimal.Parse(MaxPrice, NumberStyles.Number, CultureInfo.InvariantCulture),
        Sort: Sort switch
        {
            null or "" => null,
            "relevance" => SearchSortOption.Relevance,
            "newest" => SearchSortOption.Newest,
            "price_asc" => SearchSortOption.PriceAsc,
            "price_desc" => SearchSortOption.PriceDesc,
            _ => (SearchSortOption)(-1)
        },
        Limit: Limit is null ? 20 : int.Parse(Limit, NumberStyles.Integer, CultureInfo.InvariantCulture),
        Cursor: Cursor);
}
