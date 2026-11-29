namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Строка серверной корзины без обогащения (ответы мутаций корзины).
/// </summary>
/// <param name="LineId">UUID строки корзины.</param>
/// <param name="ProductId">UUID товара.</param>
/// <param name="Quantity">Количество единиц товара.</param>
/// <param name="Locked">Признак блокировки строки активным оформлением.</param>
/// <param name="UnavailableReason">Причина недоступности товара либо <c>null</c>.</param>
public sealed record CartLineDto(
    string LineId,
    string ProductId,
    int Quantity,
    bool Locked,
    string? UnavailableReason);
