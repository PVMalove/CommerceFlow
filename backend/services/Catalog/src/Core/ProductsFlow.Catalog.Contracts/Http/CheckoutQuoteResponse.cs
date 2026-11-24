namespace ProductsFlow.Catalog.Contracts.Http;

/// <summary>
/// Внешний контракт ответа авторитетной котировки товара для checkout.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Description">Описание товара на момент котировки.</param>
/// <param name="UnitPriceKopecks">Цена за единицу в целых копейках.</param>
/// <param name="Quantity">Количество единиц товара.</param>
/// <param name="DiscountAmount">Размер скидки в целых копейках.</param>
public sealed record CheckoutQuoteResponse(
    Guid ProductId,
    string Description,
    long UnitPriceKopecks,
    int Quantity,
    long DiscountAmount = 0);
