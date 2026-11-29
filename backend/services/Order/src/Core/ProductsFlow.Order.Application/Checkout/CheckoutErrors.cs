using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Order.Application.Checkout;

/// <summary>
/// Ошибки операций оформления заказа с устойчивыми кодами для клиентов.
/// </summary>
public static class CheckoutErrors
{
    /// <summary>
    /// Возвращает ошибку: Необходимы покупатель, ключ идемпотентности и токены каталога и оплаты.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError InvalidCheckoutRequest() => DomainError.Validation("invalid_checkout_request",
        "Необходимы покупатель, ключ идемпотентности и токены каталога и оплаты");

    /// <summary>
    /// Возвращает ошибку: Корзина пуста.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError EmptyCart() => DomainError.Validation("empty_cart", "Корзина пуста");

    /// <summary>
    /// Возвращает ошибку: Ключ идемпотентности уже использован для другого содержимого корзины.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError IdempotencyKeyConflict() => DomainError.Conflict("idempotency_key_conflict",
        "Ключ идемпотентности уже использован для другого содержимого корзины");

    /// <summary>
    /// Возвращает ошибку: Корзина уже участвует в оформлении.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError LineLocked() => DomainError.Conflict("line_locked", "Корзина уже участвует в оформлении");

    /// <summary>
    /// Возвращает ошибку: Цена каталога должна быть положительной и помещаться в поле цены заказа.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError InvalidCheckoutQuote() => DomainError.Validation("invalid_checkout_quote",
        "Цена каталога должна быть положительной и помещаться в поле цены заказа");

    /// <summary>
    /// Возвращает ошибку: Версия корзины изменилась с момента расчёта котировки.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом <c>cart_version_conflict</c>.</returns>
    public static DomainError CartVersionConflict() => DomainError.Conflict(
        "cart_version_conflict",
        "Содержимое корзины изменилось. Перечитайте корзину и запросите новую котировку.");

    /// <summary>
    /// Возвращает ошибку: Актуальная итоговая сумма отличается от подтверждённой покупателем.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом <c>checkout_total_changed</c>.</returns>
    public static DomainError CheckoutTotalChanged() => DomainError.Conflict(
        "checkout_total_changed",
        "Сумма заказа изменилась. Запросите новую котировку и подтвердите её.");

    /// <summary>
    /// Возвращает ошибку: Окно идемпотентного повтора POST (7 суток) по данному ключу истекло.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом <c>idempotency_key_expired</c>.</returns>
    public static DomainError IdempotencyKeyExpired() => DomainError.Conflict(
        "idempotency_key_expired",
        "Срок повторной отправки оформления истёк. Проверьте результат по исходному ключу.");

    /// <summary>
    /// Возвращает ошибку: Заказ по указанному ключу идемпотентности сейчас недоступен.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом <c>checkout_result_unknown</c>.</returns>
    public static DomainError CheckoutResultUnknown() => DomainError.NotFound(
        "checkout_result_unknown",
        "Результат оформления по указанному ключу сейчас недоступен.");

    /// <summary>
    /// Возвращает единый отказ получения авторитетной цены при недоступности или отказе Catalog.
    /// </summary>
    /// <returns>Ошибка <c>CATALOG_UNAVAILABLE</c> без сетевых деталей и токена покупателя.</returns>
    public static DomainError CatalogUnavailable() =>
        DomainError.Failure("CATALOG_UNAVAILABLE", "catalog-service недоступен");
}
