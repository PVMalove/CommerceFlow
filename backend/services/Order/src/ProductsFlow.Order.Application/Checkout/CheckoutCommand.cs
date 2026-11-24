using ProductsFlow.Kernel.Platform.Security;

namespace ProductsFlow.Order.Application.Checkout;

/// <summary>
/// Оформляет текущую серверную корзину участника; товары и цены не принимаются от клиента.
/// </summary>
/// <param name="Actor">Подтверждённый покупатель.</param>
/// <param name="IdempotencyKey">Непустой ключ оформления в пределах покупателя.</param>
/// <param name="BearerToken">Токен покупателя для запроса авторитетной цены каталога.</param>
/// <param name="PaymentMethodToken">Токен PSP для будущей авторизации; не номер карты.</param>
public sealed record CheckoutCommand(Actor Actor, string IdempotencyKey, string BearerToken, string PaymentMethodToken)
{
    /// <summary>
    /// Возвращает описание запроса без bearer-токена, токена PSP и ключа идемпотентности.
    /// </summary>
    /// <returns>Тип запроса и идентификатор покупателя.</returns>
    public override string ToString() => $"CheckoutCommand {{ UserId = {Actor.Id} }}";
}
