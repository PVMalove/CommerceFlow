namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Входные параметры поиска товаров (<c>GET /catalog/search</c>).
/// </summary>
/// <param name="Query">Нормализованный поисковый запрос (1..128 символов).</param>
/// <param name="Limit">Размер страницы (1..50, по умолчанию 20).</param>
/// <param name="Category">Опциональный фильтр категории.</param>
/// <param name="MinPriceMinor">Опциональная минимальная цена в копейках.</param>
/// <param name="MaxPriceMinor">Опциональная максимальная цена в копейках.</param>
/// <param name="After">Опциональный курсор следующей страницы.</param>
/// <param name="Sort">Порядок сортировки (<c>relevance</c>, <c>newest</c>, <c>price_asc</c>, <c>price_desc</c>).</param>
/// <param name="TenantId">Доверенный идентификатор витрины.</param>
public sealed record CatalogSearchQueryDto(
    string Query,
    int Limit,
    string? Category,
    long? MinPriceMinor,
    long? MaxPriceMinor,
    string? After,
    string Sort,
    string? TenantId = null);
