namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Входные параметры оформления заказа (<c>POST /orders/checkout</c>).
/// </summary>
/// <param name="IdempotencyKey">Канонический UUID ключа идемпотентности из заголовка <c>Idempotency-Key</c>.</param>
/// <param name="CartVersion">Подтверждённая версия корзины.</param>
/// <param name="ExpectedTotalMinor">Подтверждённая сумма заказа в копейках.</param>
/// <param name="ExpectedCurrency">Валюта подтверждённой суммы (<c>RUB</c>).</param>
/// <param name="PaymentMethodToken">Непрозрачный токен PSP.</param>
public sealed record CheckoutInputDto(
    Guid IdempotencyKey,
    Guid CartVersion,
    long ExpectedTotalMinor,
    string ExpectedCurrency,
    string PaymentMethodToken)
{
    /// <summary>
    /// Возвращает безопасное представление без PSP-токена и ключа идемпотентности.
    /// </summary>
    public override string ToString() => $"CheckoutInputDto {{ CartVersion = {CartVersion:D}, ExpectedTotalMinor = {ExpectedTotalMinor} }}";
}
