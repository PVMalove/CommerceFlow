namespace ProductsFlow.Order.Domain.ValueObjects;

/// <summary>
/// Привязка ключа оформления к пользователю, снимку запроса, версии HMAC и заказу.
/// Поддерживает исторический формат v1, полный формат v2 (7 суток) и сокращённую привязку после компактизации (90+ суток).
/// </summary>
/// <param name="UserId">Идентификатор пользователя.</param>
/// <param name="Key">Ключ идемпотентности оформления в пределах пользователя.</param>
/// <param name="RequestFingerprint">Канонический отпечаток строк корзины (v1) для совместимости.</param>
/// <param name="OrderId">Идентификатор заказа.</param>
/// <param name="CreatedAt">Время создания записи с часовым поясом (UTC).</param>
/// <param name="KeyUuid">Канонический UUID ключа идемпотентности (для BFF checkout).</param>
/// <param name="FingerprintFormat">Формат отпечатка (<c>null</c> = исторический v1, <c>2</c> = HMAC v2).</param>
/// <param name="RequestFingerprintV2">HMAC-SHA256 отпечаток v2 (удаляется при компактизации после 7 суток).</param>
/// <param name="FingerprintKeyVersion">Версия ключа HMAC для <paramref name="RequestFingerprintV2"/>.</param>
/// <param name="TenantId">Подтверждённый контекст витрины либо <c>null</c>.</param>
/// <param name="CompactedAt">Время компактизации записи (удаления HMAC после окна повторов).</param>
public sealed record IdempotencyKeyRecord(
    Guid UserId,
    string Key,
    string RequestFingerprint,
    Guid OrderId,
    DateTimeOffset CreatedAt,
    Guid? KeyUuid = null,
    short? FingerprintFormat = null,
    string? RequestFingerprintV2 = null,
    string? FingerprintKeyVersion = null,
    string? TenantId = null,
    DateTimeOffset? CompactedAt = null);
