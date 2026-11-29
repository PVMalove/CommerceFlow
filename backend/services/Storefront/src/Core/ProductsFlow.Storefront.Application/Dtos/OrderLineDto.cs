namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Товарная строка заказа.
/// </summary>
/// <param name="LineId">UUID строки заказа.</param>
/// <param name="ProductId">UUID товара.</param>
/// <param name="Quantity">Количество единиц товара.</param>
/// <param name="UnitPrice">Цена единицы товара.</param>
public sealed record OrderLineDto(
    string LineId,
    string ProductId,
    int Quantity,
    MoneyDto UnitPrice);
