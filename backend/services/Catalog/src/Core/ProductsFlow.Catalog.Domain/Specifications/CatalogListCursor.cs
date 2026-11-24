namespace ProductsFlow.Catalog.Domain.Specifications;

/// <summary>
/// Позиция списка каталога для выбранного порядка сортировки.
/// </summary>
/// <param name="Sort">Порядок сортировки каталога.</param>
/// <param name="DateValue">Временная часть курсора; <c>null</c>, если выбранная сортировка её не использует.</param>
/// <param name="PriceValue">Точная ценовая часть курсора; <c>null</c>, если выбранная сортировка её не использует.</param>
/// <param name="ProductId">Идентификатор товара.</param>
public sealed record CatalogListCursor(
    ProductListSortOption Sort,
    DateTimeOffset? DateValue,
    decimal? PriceValue,
    Guid ProductId);
