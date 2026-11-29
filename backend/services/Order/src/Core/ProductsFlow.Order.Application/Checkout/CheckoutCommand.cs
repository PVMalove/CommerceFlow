using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Application.Views;

namespace ProductsFlow.Order.Application.Checkout;

/// <summary>
/// Команда CQRS оформления текущей серверной корзины покупателя; товары и цены не принимаются от клиента.
/// </summary>
/// <param name="Actor">Подтверждённый покупатель.</param>
/// <param name="IdempotencyKey">Непустой ключ оформления в пределах покупателя.</param>
/// <param name="BearerToken">Токен покупателя для запроса авторитетной цены каталога.</param>
/// <param name="PaymentMethodToken">Токен PSP для будущей авторизации; не номер карты.</param>
/// <param name="CartVersion">Опциональная подтверждённая версия корзины (обязательна для BFF gRPC v2).</param>
/// <param name="ExpectedTotalKopecks">Опциональная подтверждённая сумма заказа в копейках (обязательна для BFF gRPC v2).</param>
/// <param name="ExpectedCurrency">Опциональная валюта подтверждённой суммы (<c>RUB</c>).</param>
/// <param name="TenantId">Опциональный доверенный идентификатор витрины.</param>
public sealed record CheckoutCommand(
    Actor Actor,
    string IdempotencyKey,
    string BearerToken,
    string PaymentMethodToken,
    Guid? CartVersion = null,
    long? ExpectedTotalKopecks = null,
    string? ExpectedCurrency = null,
    string? TenantId = null) : ICommand<OrderView>
{
    /// <summary>
    /// Признак строгого режима BFF checkout v2 с проверкой <see cref="CartVersion"/> и <see cref="ExpectedTotalKopecks"/>.
    /// </summary>
    public bool IsStrictVersionedCheckout => CartVersion.HasValue || ExpectedTotalKopecks.HasValue;

    /// <summary>
    /// Возвращает безопасное описание команды без bearer-токена, токена PSP и ключа идемпотентности.
    /// </summary>
    /// <returns>Тип команды и идентификатор покупателя.</returns>
    public override string ToString() => $"CheckoutCommand {{ UserId = {Actor?.Id ?? Guid.Empty} }}";
}
