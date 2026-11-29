namespace ProductsFlow.Observability.Hardening;

/// <summary>
/// Именованные политики дифференцированного Rate Limiting для ресурсоёмких эндпоинтов ProductsFlow.
/// Применяются поверх глобального per-IP лимита через <c>.RequireRateLimiting(...)</c>.
/// </summary>
public static class ProductsFlowRateLimitPolicies
{
    /// <summary>
    /// Строгий лимит для критичных мутаций и саг (<c>POST /api/v1/orders/checkout</c>, деактивация пользователя).
    /// </summary>
    public const string StrictWrite = "strict-write";

    /// <summary>
    /// Выделенный лимит для полнотекстового поиска (<c>GET /api/v1/products/search</c>).
    /// </summary>
    public const string Search = "search";

    /// <summary>
    /// Строгий лимит для загрузки бинарных медиафайлов (изображения товаров, голосовые обращения Whisper/S3).
    /// </summary>
    public const string Upload = "upload";

    /// <summary>
    /// Отдельный лимит для входящих Telegram Webhook (<c>POST /api/v1/support/telegram/webhook</c>).
    /// </summary>
    public const string Webhook = "webhook";
}
