using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Application.Products.Queries;

/// <summary>
/// Запрос публичной витрины без персональных обходов видимости.
/// </summary>
/// <param name="Limit">Размер страницы от одного до ста.</param>
/// <param name="After">Курсор следующей страницы либо <c>null</c>.</param>
/// <param name="Before">Курсор предыдущей страницы либо <c>null</c>.</param>
/// <param name="Category">Категория либо <c>null</c>.</param>
/// <param name="MinPrice">Минимальная точная цена в рублях либо <c>null</c>.</param>
/// <param name="MaxPrice">Максимальная точная цена в рублях либо <c>null</c>.</param>
/// <param name="Sort">Порядок витрины.</param>
public sealed record ListProductsQuery(
    int Limit = 20,
    string? After = null,
    string? Before = null,
    string? Category = null,
    decimal? MinPrice = null,
    decimal? MaxPrice = null,
    ProductListSortOption Sort = ProductListSortOption.Newest) : IQuery<Page<ProductView>>;
