namespace ProductsFlow.Order.Domain.ValueObjects;

/// <summary>
/// Привязка ключа оформления к пользователю, снимку запроса и заказу.
/// </summary>
/// <param name="UserId">Идентификатор пользователя.</param>
/// <param name="Key">Ключ идемпотентности оформления в пределах пользователя.</param>
/// <param name="RequestFingerprint">Канонический отпечаток строк корзины для проверки повтора запроса.</param>
/// <param name="OrderId">Идентификатор заказа.</param>
/// <param name="CreatedAt">Время создания записи с часовым поясом.</param>
public sealed record IdempotencyKeyRecord(
    Guid UserId,
    string Key,
    string RequestFingerprint,
    Guid OrderId,
    DateTimeOffset CreatedAt);
