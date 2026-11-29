namespace ProductsFlow.Storefront.Application.Abstractions;

/// <summary>
/// Состояние Web-сессии покупателя в защищённом серверном хранилище Redis (токены шифруются AES-256-GCM при сохранении).
/// </summary>
/// <param name="SessionId">Непрозрачный криптографически стойкий идентификатор сессии (значение cookie <c>__Host-pf_session</c>).</param>
/// <param name="UserId">Идентификатор покупателя (<c>sub</c>/<c>pf_user_id</c>).</param>
/// <param name="CsrfToken">Односессионный CSRF-токен для мутаций Web.</param>
/// <param name="AccessToken">Токен доступа покупателя для аудитории <c>productsflow-bff</c>.</param>
/// <param name="AccessTokenExpiresAtUtc">Время истечения <see cref="AccessToken"/> в UTC.</param>
/// <param name="RefreshToken">Токен обновления OIDC либо <c>null</c>.</param>
/// <param name="IdToken">OIDC <c>id_token</c> для корректного завершения сессии у провайдера либо <c>null</c>.</param>
/// <param name="CreatedAtUtc">Время создания сессии в UTC.</param>
public sealed record BffSessionData(
    string SessionId,
    Guid UserId,
    string CsrfToken,
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAtUtc,
    string? RefreshToken,
    string? IdToken,
    DateTimeOffset CreatedAtUtc)
{
    /// <summary>
    /// Возвращает безопасное представление без секретных токенов и идентификатора сессии.
    /// </summary>
    public override string ToString() => $"BffSessionData {{ UserId = {UserId:D}, ExpiresAt = {AccessTokenExpiresAtUtc:O} }}";
}
