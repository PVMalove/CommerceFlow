namespace ProductsFlow.Catalog.Application.Pagination;

/// <summary>
/// Непрозрачный курсор <c>search_after</c> для публичного поиска OpenSearch.
/// Содержит режим сортировки, числовое значение границы сортировки и <c>ProductId</c> как детерминированный тай-брейкер.
/// </summary>
/// <param name="Sort">Порядок сортировки поиска.</param>
/// <param name="SortValue">Числовое значение поля сортировки (score, цена или timestamp в миллисекундах).</param>
/// <param name="ProductId">Идентификатор товара-тайбрейкера.</param>
public sealed record SearchCursor(
    SearchSortOption Sort,
    double SortValue,
    Guid ProductId);
