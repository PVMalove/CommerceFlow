namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Авторитетная предварительная котировка заказа (<c>GET /orders/checkout-quote</c>).
/// </summary>
/// <param name="CartVersion">Подтверждённая версия корзины.</param>
/// <param name="Total">Итоговая расчётная сумма заказа.</param>
public sealed record CheckoutQuoteDto(string CartVersion, MoneyDto Total);
