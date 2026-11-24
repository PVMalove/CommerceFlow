namespace ProductsFlow.Catalog.Application.ReadModels;

/// <summary>
/// Порядки сортировки сборной витрины в выделенной PostgreSQL Read-Model БД (включая популярность из сервиса <c>Order</c>).
/// </summary>
public enum CatalogProductCardSortOption
{
    /// <summary>
    /// Сначала новые товары.
    /// </summary>
    Newest = 1,

    /// <summary>
    /// По возрастанию цены.
    /// </summary>
    PriceAsc = 2,

    /// <summary>
    /// По убыванию цены.
    /// </summary>
    PriceDesc = 3,

    /// <summary>
    /// По количеству завершённых продаж (<c>TotalSoldCount DESC</c>, данные проецируются из <c>Order</c>).
    /// </summary>
    Popular = 4
}
