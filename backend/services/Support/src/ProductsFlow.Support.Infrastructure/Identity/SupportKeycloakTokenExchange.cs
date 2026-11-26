using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace ProductsFlow.Support.Infrastructure.Identity;

/// <summary>Настройки Standard Token Exchange для запроса минимального профиля Identity из Support.</summary>
public sealed class SupportKeycloakExchangeOptions
{
    /// <summary>Точный HTTPS issuer realm Keycloak.</summary>
    public Uri? Authority
    {
        get;
        set;
    }

    /// <summary>Конфиденциальный клиент Support, совпадающий с его входящей аудиторией.</summary>
    public string ClientId
    {
        get;
        set;
    } = "support-api";

    /// <summary>Секрет конфиденциального клиента Support из Secret.</summary>
    public string ClientSecret
    {
        get;
        set;
    } = "";

    /// <summary>Аудитория минимального профиля Identity.</summary>
    public string Audience
    {
        get;
        set;
    } = "identity-profile";

    /// <summary>Scope с mapper целевой аудитории профиля.</summary>
    public string Scope
    {
        get;
        set;
    } = "identity-profile";
}

/// <summary>Обменивает access token Support на ограниченный токен профиля Identity через Standard Token Exchange.</summary>
public sealed class SupportKeycloakTokenExchange(HttpClient client, IOptions<SupportKeycloakExchangeOptions> options)
{
    private const string AccessTokenType = "urn:ietf:params:oauth:token-type:access_token";

    /// <summary>
    /// Возвращает обменянный bearer с аудиторией профиля или <c>null</c>, если Keycloak отклонил субъект.
    /// Сетевые и серверные сбои (5xx) пробрасываются для ответа 503.
    /// </summary>
    public async Task<string?> ExchangeAsync(string subjectToken, CancellationToken cancellationToken)
    {
        var configuration = options.Value;
        using var content = new FormUrlEncodedContent(
        [
            new("grant_type", "urn:ietf:params:oauth:grant-type:token-exchange"),
            new("subject_token", subjectToken),
            new("subject_token_type", AccessTokenType),
            new("requested_token_type", AccessTokenType),
            new("audience", configuration.Audience),
            new("scope", configuration.Scope),
            new("client_id", configuration.ClientId),
            new("client_secret", configuration.ClientSecret)
        ]);
        using var response = await client.PostAsync(
            configuration.Authority!.AbsoluteUri + "/protocol/openid-connect/token",
            content, cancellationToken);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken),
            new JsonDocumentOptions { MaxDepth = 8 });
        var body = document.RootElement;
        if (body.ValueKind != JsonValueKind.Object
            || !body.TryGetProperty("issued_token_type", out var type) || !type.ValueEquals(AccessTokenType)
            || !body.TryGetProperty("access_token", out var token) || token.ValueKind != JsonValueKind.String
            || token.GetString() is not { Length: > 0 and <= 16 * 1024 } accessToken
            || !IsSafeToken(accessToken))
        {
            throw new HttpRequestException("Keycloak returned an invalid token exchange response.");
        }

        return accessToken;
    }

    private static bool IsSafeToken(string token)
    {
        foreach (var ch in token)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                return false;
            }
        }

        return true;
    }
}
