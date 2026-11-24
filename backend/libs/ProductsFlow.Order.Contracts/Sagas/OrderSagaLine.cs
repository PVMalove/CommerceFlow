namespace ProductsFlow.Order.Contracts.Sagas;

/// <summary>
/// Строка заказа со снимком цены в копейках.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Quantity">Положительное количество единиц.</param>
/// <param name="UnitPriceKopecks">Цена единицы в копейках.</param>
public sealed record OrderSagaLine(Guid ProductId, int Quantity, long UnitPriceKopecks);
