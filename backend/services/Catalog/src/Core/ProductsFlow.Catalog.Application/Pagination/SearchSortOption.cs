namespace ProductsFlow.Catalog.Application.Pagination;

/// <summary>
/// Порядки сортировки публичного поиска OpenSearch (включая релевантность по умолчанию при текстовом запросе).
/// </summary>
public enum SearchSortOption
{
    /// <summary>
    /// По релевантности совпадения OpenSearch (<c>relevance</c>).
    /// </summary>
    Relevance = 1,

    /// <summary>
    /// По возрастанию цены (<c>price_asc</c>).
    /// </summary>
    PriceAsc = 2,

    /// <summary>
    /// По убыванию цены (<c>price_desc</c>).
    /// </summary>
    PriceDesc = 3,

    /// <summary>
    /// Сначала новые товары (<c>newest</c>).
    /// </summary>
    Newest = 4
}
