namespace ProductsFlow.Order.Application.Views;

/// <summary>
/// Прикладное представление товарной строки заказа с точной ценой в рублях (<see cref="decimal"/>) и копейках.
/// </summary>
/// <param name="Id">Идентификатор строки заказа.</param>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Quantity">Количество единиц товара.</param>
/// <param name="UnitPrice">Цена единицы товара в рублях (<see cref="decimal"/>).</param>
/// <param name="LineTotal">Стоимость строки (<c>UnitPrice * Quantity</c>) в рублях.</param>
/// <param name="UnitPriceKopecks">Цена единицы товара в целых копейках (<see cref="MidpointRounding.AwayFromZero"/>).</param>
public sealed record OrderLineView(
    Guid Id,
    Guid ProductId,
    int Quantity,
    decimal UnitPrice,
    decimal LineTotal,
    long UnitPriceKopecks);
