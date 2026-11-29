using System.Text.Json.Serialization;

namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Метаданные ответа чтения корзины (<c>GET /cart</c>).
/// Поле <c>product_details_status</c> добавляется только при деградации обогащения из Catalog.
/// </summary>
/// <param name="ProductDetailsStatus">Значение <c>"unavailable"</c>, если пакетный запрос в Catalog завершился сбоем; иначе <c>null</c> (не сериализуется).</param>
public sealed record CartReadMetaDto(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? ProductDetailsStatus = null);
