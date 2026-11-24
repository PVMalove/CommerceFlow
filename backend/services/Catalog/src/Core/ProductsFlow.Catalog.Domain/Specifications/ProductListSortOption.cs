namespace ProductsFlow.Catalog.Domain.Specifications;

/// <summary>
/// Допустимые порядки сортировки каталога.
/// </summary>
public enum ProductListSortOption
{
    /// <summary>
    /// Сначала новые записи.
    /// </summary>
    Newest,

    /// <summary>
    /// Цена возрастает.
    /// </summary>
    PriceAsc,

    /// <summary>
    /// Цена убывает.
    /// </summary>
    PriceDesc
}
