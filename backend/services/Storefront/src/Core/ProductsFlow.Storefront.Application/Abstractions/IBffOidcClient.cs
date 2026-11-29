namespace ProductsFlow.Storefront.Application.Abstractions;

/// <summary>
/// Порт OIDC Authorization Code + PKCE S256 клиента Keycloak для Web-канала BFF.
/// </summary>
public interface IBffOidcClient
{
    /// <summary>Строит URL перенаправления на страницу авторизации Keycloak с PKCE S256.</summary>
    Uri BuildAuthorizationUrl(string state, string nonce, string codeChallenge);

    /// <summary>Обменивает одноразовый код авторизации на токены и проверяет <c>nonce</c>.</summary>
    Task<BffOutcome<BffOidcTokenResponse>> ExchangeAuthorizationCodeAsync(
        string code,
        string codeVerifier,
        string expectedNonce,
        CancellationToken cancellationToken);

    /// <summary>Обновляет истёкший access token Web-сессии по refresh-токену.</summary>
    Task<BffOutcome<BffOidcTokenResponse>> RefreshSessionAsync(
        string refreshToken,
        CancellationToken cancellationToken);

    /// <summary>Отзывает сессию/refresh-токен у провайдера при выходе (best-effort).</summary>
    Task RevokeSessionAsync(string? refreshToken, string? idToken, CancellationToken cancellationToken);
}
