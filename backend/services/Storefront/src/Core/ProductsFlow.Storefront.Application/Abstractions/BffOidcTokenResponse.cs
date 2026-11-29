namespace ProductsFlow.Storefront.Application.Abstractions;

/// <summary>
/// Результат обмена кода авторизации или refresh-токена в Keycloak для Web-канала.
/// </summary>
/// <param name="UserId">Проверенный UUID пользователя.</param>
/// <param name="AccessToken">Токен доступа для <c>productsflow-bff</c>.</param>
/// <param name="ExpiresAtUtc">Время истечения <see cref="AccessToken"/> в UTC.</param>
/// <param name="RefreshToken">Токен обновления либо <c>null</c>.</param>
/// <param name="IdToken">OIDC <c>id_token</c> либо <c>null</c>.</param>
public sealed record BffOidcTokenResponse(
    Guid UserId,
    string AccessToken,
    DateTimeOffset ExpiresAtUtc,
    string? RefreshToken,
    string? IdToken)
{
    /// <summary>
    /// Возвращает безопасное представление без токенов.
    /// </summary>
    public override string ToString() => $"BffOidcTokenResponse {{ UserId = {UserId:D}, ExpiresAt = {ExpiresAtUtc:O} }}";
}
