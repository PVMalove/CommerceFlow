namespace ProductsFlow.Order.Application.Checkout;

/// <summary>
/// Результат предварительного расчёта суммы корзины по авторитетным ценам Catalog.
/// </summary>
/// <param name="CartVersion">Версия корзины, для которой рассчитана сумма.</param>
/// <param name="TotalKopecks">Итоговая сумма заказа в целых копейках.</param>
/// <param name="Currency">Валюта суммы (<c>RUB</c>).</param>
public sealed record CheckoutQuoteView(
    Guid CartVersion,
    long TotalKopecks,
    string Currency);
