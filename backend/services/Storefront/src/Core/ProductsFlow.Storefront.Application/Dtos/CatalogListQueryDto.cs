namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Входные параметры списка товаров витрины (<c>GET /catalog/products</c>).
/// </summary>
/// <param name="Limit">Размер страницы (1..50, по умолчанию 20).</param>
/// <param name="Category">Опциональный фильтр категории.</param>
/// <param name="MinPriceMinor">Опциональная минимальная цена в копейках.</param>
/// <param name="MaxPriceMinor">Опциональная максимальная цена в копейках.</param>
/// <param name="After">Опциональный непрозрачный курсор пагинации.</param>
/// <param name="Sort">Порядок сортировки (<c>newest</c>, <c>price_asc</c>, <c>price_desc</c>, <c>popular</c>).</param>
/// <param name="OnlyInStock">Признак фильтрации только по товарам в наличии.</param>
/// <param name="TenantId">Доверенный идентификатор витрины.</param>
public sealed record CatalogListQueryDto(
    int Limit,
    string? Category,
    long? MinPriceMinor,
    long? MaxPriceMinor,
    string? After,
    string Sort,
    bool OnlyInStock,
    string? TenantId = null);
