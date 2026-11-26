using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Application.Products.Queries;
using ProductsFlow.Catalog.Domain.Specifications;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.ListProducts;

/// <summary>
/// Параметры запроса списка витрины (<c>GET /api/v1/products</c>), привязываемые через <c>[AsParameters]</c> на стеке (0 аллокаций DTO).
/// </summary>
internal readonly record struct ListProductsRequest(
    [property: FromQuery(Name = "limit")] string? Limit,
    [property: FromQuery(Name = "after")] string? After,
    [property: FromQuery(Name = "before")] string? Before,
    [property: FromQuery(Name = "category")]
    string? Category,
    [property: FromQuery(Name = "min_price")]
    string? MinPrice,
    [property: FromQuery(Name = "max_price")]
    string? MaxPrice,
    [property: FromQuery(Name = "sort")] string? Sort)
{
    public ListProductsQuery ToQuery() => new(
        Limit: Limit is null
            ? 20
            : int.TryParse(Limit, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLimit)
                ? parsedLimit
                : -1,
        After: After,
        Before: Before,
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
            null or "newest" => ProductListSortOption.Newest,
            "price_asc" => ProductListSortOption.PriceAsc,
            "price_desc" => ProductListSortOption.PriceDesc,
            _ => (ProductListSortOption)(-1)
        });
}
