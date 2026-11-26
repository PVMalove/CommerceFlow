using ProductsFlow.Catalog.Application.Pagination;

namespace ProductsFlow.Catalog.Application.Search;

/// <summary>
/// Проверенные критерии запроса публичного поиска для передачи в <see cref="Abstractions.IProductSearchReader"/>.
/// </summary>
/// <param name="Query">Полнотекстовая строка поиска либо <c>null</c>.</param>
/// <param name="Category">Фильтр по категории либо <c>null</c>.</param>
/// <param name="MinPrice">Минимальная цена в рублях либо <c>null</c>.</param>
/// <param name="MaxPrice">Максимальная цена в рублях либо <c>null</c>.</param>
/// <param name="Sort">Разрешённый порядок сортировки.</param>
/// <param name="Limit">Размер страницы от 1 до 100.</param>
/// <param name="Cursor">Декодированный курсор <c>search_after</c> либо <c>null</c>.</param>
public sealed record ProductSearchCriteria(
    string? Query,
    string? Category,
    decimal? MinPrice,
    decimal? MaxPrice,
    SearchSortOption Sort,
    int Limit,
    SearchCursor? Cursor)
{
    /// <summary>Tenant ресурса или запроса. Null используется для доверенных legacy-операций.</summary>
    public Guid? TenantId
    {
        get;
        init;
    }
}
