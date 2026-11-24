namespace ProductsFlow.Catalog.Application.Products;

/// <summary>
/// Авторитетная цена единицы товара для checkout; скидка пока не применяется.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Description">Описание товара из каталога.</param>
/// <param name="UnitPriceKopecks">Цена единицы в целых копейках.</param>
/// <param name="Quantity">Проверенное положительное количество.</param>
/// <param name="DiscountAmount">Скидка в целых копейках; сейчас всегда <c>0</c>.</param>
public sealed record CheckoutQuoteView(
    Guid ProductId,
    string Description,
    long UnitPriceKopecks,
    int Quantity,
    long DiscountAmount = 0);
