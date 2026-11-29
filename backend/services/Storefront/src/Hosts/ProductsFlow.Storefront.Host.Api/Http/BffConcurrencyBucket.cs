namespace ProductsFlow.Storefront.Host.Api.Http;

/// <summary>
/// Класс ограничения конкурентности маршрутов BFF (Bulkhead на уровне групп эндпоинтов).
/// </summary>
public enum BffConcurrencyBucket
{
    /// <summary>Публичные чтения витрины и поиска.</summary>
    Catalog,

    /// <summary>Профиль, корзина, просмотр и отмена заказов.</summary>
    Customer,

    /// <summary>Котировка, оформление заказа и восстановление результата checkout.</summary>
    Checkout
}
