using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Application.Search.Queries;

/// <summary>
/// Запрос публичного поиска товаров через OpenSearch (с Redis-кэшированием через Scrutor на Шаге 4).
/// </summary>
/// <param name="Query">Поисковая строка либо <c>null</c>.</param>
/// <param name="Category">Фильтр по категории либо <c>null</c>.</param>
/// <param name="MinPrice">Минимальная цена в рублях либо <c>null</c>.</param>
/// <param name="MaxPrice">Максимальная цена в рублях либо <c>null</c>.</param>
/// <param name="Sort">Явный порядок сортировки либо <c>null</c> для выбора по умолчанию (<c>Relevance</c> / <c>Newest</c>).</param>
/// <param name="Limit">Размер страницы от 1 до 100.</param>
/// <param name="Cursor">Непрозрачный курсор <c>search_after</c> либо <c>null</c>.</param>
public sealed record SearchProductsQuery(
    string? Query = null,
    string? Category = null,
    decimal? MinPrice = null,
    decimal? MaxPrice = null,
    SearchSortOption? Sort = null,
    int Limit = 20,
    string? Cursor = null) : IQuery<Page<ProductView>>;
