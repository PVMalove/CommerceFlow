namespace ProductsFlow.Storefront.Application.Errors;

/// <summary>
/// Фабрики нормализованных публичных ошибок BFF (<c>bff-spec.md</c> §8).
/// </summary>
public static class BffErrors
{
    /// <summary>Ошибка 400: некорректные параметры запроса или пути.</summary>
    public static BffError InvalidQuery(string message, IReadOnlyList<BffErrorDetail>? details = null) =>
        new(400, "invalid_query", message, details);

    /// <summary>Ошибка 400: некорректный или устаревший курсор пагинации.</summary>
    public static BffError InvalidCursor(string message = "Некорректный или устаревший курсор пагинации.") =>
        new(400, "invalid_cursor", message, [new BffErrorDetail("after", "invalid_cursor", message)]);

    /// <summary>Ошибка 400: некорректный или просроченный OIDC callback.</summary>
    public static BffError InvalidOidcCallback() =>
        new(400, "invalid_oidc_callback", "Начните вход заново.");

    /// <summary>Ошибка 400: пользователь отменил вход у провайдера.</summary>
    public static BffError LoginCancelled() =>
        new(400, "login_cancelled", "Вход отменён.");

    /// <summary>Ошибка 401: отсутствует или недействительна сессия / Bearer-токен.</summary>
    public static BffError Unauthenticated(string message = "Требуется авторизация.") =>
        new(401, "unauthenticated", message);

    /// <summary>Ошибка 403: не прошёл проверку Origin или X-CSRF-Token.</summary>
    public static BffError CsrfFailed() =>
        new(403, "csrf_failed", "Не удалось подтвердить источник запроса.");

    /// <summary>Ошибка 403: доступ к ресурсу запрещён.</summary>
    public static BffError Forbidden(string message = "Доступ запрещён.") =>
        new(403, "forbidden", message);

    /// <summary>Ошибка 404: товар не найден.</summary>
    public static BffError ProductNotFound() =>
        new(404, "product_not_found", "Товар не найден.");

    /// <summary>Ошибка 404: строка корзины не найдена.</summary>
    public static BffError CartLineNotFound() =>
        new(404, "cart_line_not_found", "Строка корзины не найдена.");

    /// <summary>Ошибка 404: заказ не найден.</summary>
    public static BffError OrderNotFound() =>
        new(404, "order_not_found", "Заказ не найден.");

    /// <summary>Ошибка 404: результат оформления по указанному ключу недоступен.</summary>
    public static BffError CheckoutResultUnknown() =>
        new(404, "checkout_result_unknown", "Результат оформления по указанному ключу сейчас недоступен.");

    /// <summary>Ошибка 409: корзина пуста.</summary>
    public static BffError EmptyCart() =>
        new(409, "empty_cart", "Корзина пуста.");

    /// <summary>Ошибка 409: версия корзины изменилась.</summary>
    public static BffError CartVersionConflict() =>
        new(409, "cart_version_conflict", "Содержимое корзины изменилось. Обновите корзину и повторите попытку.");

    /// <summary>Ошибка 409: сумма заказа изменилась относительно подтверждённой.</summary>
    public static BffError CheckoutTotalChanged() =>
        new(409, "checkout_total_changed", "Итоговая сумма заказа изменилась. Запросите новую котировку.");

    /// <summary>Ошибка 409: корзина уже участвует в оформлении.</summary>
    public static BffError LineLocked() =>
        new(409, "line_locked", "Корзина уже участвует в оформлении заказа.");

    /// <summary>Ошибка 409: ключ идемпотентности использован с другими параметрами.</summary>
    public static BffError IdempotencyKeyConflict() =>
        new(409, "idempotency_key_conflict", "Ключ идемпотентности уже использован для другого запроса.");

    /// <summary>Ошибка 409: окно повтора POST по ключу идемпотентности истекло.</summary>
    public static BffError IdempotencyKeyExpired() =>
        new(409, "idempotency_key_expired", "Окно повтора оформления истекло. Проверьте результат заказа по ключу.");

    /// <summary>Ошибка 409: заказ уже нельзя отменить.</summary>
    public static BffError OrderCannotCancel() =>
        new(409, "order_cannot_cancel", "Заказ уже нельзя отменить на текущем этапе.");

    /// <summary>Ошибка 415: неподдерживаемый Content-Type.</summary>
    public static BffError UnsupportedMediaType() =>
        new(415, "unsupported_media_type", "Ожидается заголовок Content-Type: application/json.");

    /// <summary>Ошибка 422: некорректное тело JSON-запроса.</summary>
    public static BffError InvalidBody(string message, IReadOnlyList<BffErrorDetail>? details = null) =>
        new(422, "invalid_body", message, details);

    /// <summary>Ошибка 429: превышен лимит запросов.</summary>
    public static BffError RateLimited(int retryAfterSeconds = 10) =>
        new(429, "rate_limited", "Слишком много запросов. Повторите позже.", RetryAfterSeconds: retryAfterSeconds);

    /// <summary>Ошибка 502: некорректный ответ внутреннего сервиса.</summary>
    public static BffError BadGateway(string message = "Внутренний сервис вернул некорректный ответ.") =>
        new(502, "bad_gateway", message);

    /// <summary>Ошибка 503: сервис временно недоступен.</summary>
    public static BffError UpstreamUnavailable(string message = "Сервис временно недоступен. Повторите позже.") =>
        new(503, "upstream_unavailable", message);

    /// <summary>Ошибка 504: превышен таймаут ожидания внутреннего сервиса.</summary>
    public static BffError UpstreamTimeout(string message = "Превышено время ожидания ответа сервиса.") =>
        new(504, "upstream_timeout", message);
}
