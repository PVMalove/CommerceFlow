namespace ProductsFlow.Storefront.Application.Errors;

/// <summary>
/// Нормализованная ошибка уровня BFF с HTTP-статусом, стабильным публичным кодом и опциональными деталями.
/// </summary>
/// <param name="HttpStatusCode">HTTP-статус публичного ответа BFF.</param>
/// <param name="Code">Устойчивый публичный код ошибки в <c>snake_case</c>.</param>
/// <param name="Message">Безопасное сообщение для клиента.</param>
/// <param name="Details">Опциональный список нарушений полей.</param>
/// <param name="RetryAfterSeconds">Рекомендуемая пауза повтора в секундах (для 429/503).</param>
public sealed record BffError(
    int HttpStatusCode,
    string Code,
    string Message,
    IReadOnlyList<BffErrorDetail>? Details = null,
    int? RetryAfterSeconds = null)
{
    /// <summary>
    /// Преобразует ошибку в публичный JSON-конверт <see cref="BffErrorResponse"/>.
    /// </summary>
    /// <returns>Конверт ошибки для сериализации в HTTP-ответ.</returns>
    public BffErrorResponse ToResponse() =>
        new(new BffErrorBody(Code, Message, Details is { Count: > 0 } ? Details : null));
}
