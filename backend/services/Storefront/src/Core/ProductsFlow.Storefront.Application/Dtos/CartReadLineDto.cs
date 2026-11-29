namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Строка серверной корзины при чтении с включённым обогащением из Catalog (<c>GET /cart</c>).
/// </summary>
/// <param name="LineId">UUID строки корзины.</param>
/// <param name="ProductId">UUID товара.</param>
/// <param name="Quantity">Количество единиц товара.</param>
/// <param name="Locked">Признак блокировки строки активным оформлением.</param>
/// <param name="UnavailableReason">Причина недоступности товара либо <c>null</c>.</param>
/// <param name="Product">Обогащённые данные товара либо <c>null</c> при недоступности Catalog или отсутствии товара.</param>
public sealed record CartReadLineDto(
    string LineId,
    string ProductId,
    int Quantity,
    bool Locked,
    string? UnavailableReason,
    CartProductDto? Product);
