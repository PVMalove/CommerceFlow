namespace ProductsFlow.Catalog.Application.ReadModels;

/// <summary>
/// Параметры чтения сборной витрины из выделенной PostgreSQL Read-Model БД.
/// </summary>
/// <param name="Limit">Размер страницы от 1 до 100.</param>
/// <param name="Category">Фильтр по категории либо <c>null</c>.</param>
/// <param name="MinPrice">Минимальная цена в рублях либо <c>null</c>.</param>
/// <param name="MaxPrice">Максимальная цена в рублях либо <c>null</c>.</param>
/// <param name="OnlyInStock">При <c>true</c> возвращает только товары с <c>AvailableStock &gt; 0</c>.</param>
/// <param name="Sort">Порядок сортировки (включая <see cref="CatalogProductCardSortOption.Popular"/>).</param>
/// <param name="AfterCursor">Непрозрачный курсор следующей страницы либо <c>null</c>.</param>
public sealed record ProductCardListCriteria(
    int Limit,
    string? Category,
    decimal? MinPrice,
    decimal? MaxPrice,
    bool OnlyInStock,
    CatalogProductCardSortOption Sort,
    string? AfterCursor)
{
    /// <summary>Tenant ресурса или запроса. Null используется для доверенных legacy-операций.</summary>
    public Guid? TenantId
    {
        get;
        init;
    }
}
