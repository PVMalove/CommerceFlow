using System.Net;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.IdentityClient;

/// <summary>Настройки ограниченного token exchange для авторитетного запроса профиля Identity.</summary>
public sealed class KeycloakIdentityExchangeOptions
{
    /// <summary>Доверенный realm Keycloak.</summary>
    public Uri? Authority
    {
        get;
        set;
    }

    /// <summary>Конфиденциальный клиент Catalog, совпадающий с его входящей аудиторией.</summary>
    public string ClientId
    {
        get;
        set;
    } = "";

    /// <summary>Секрет клиента из Secret.</summary>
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

    /// <summary>Scope с mapper целевой аудитории на клиенте Catalog.</summary>
    public string Scope
    {
        get;
        set;
    } = "identity-profile";
}

/// <summary>Получает ограниченный bearer профиля с помощью Standard Token Exchange Keycloak.</summary>
public sealed class KeycloakIdentityTokenExchange(HttpClient client, IOptions<KeycloakIdentityExchangeOptions> options)
{
    private const string AccessTokenType = "urn:ietf:params:oauth:token-type:access_token";

    /// <summary>Обменивает предъявленный Catalog access token на bearer с ранее настроенной аудиторией профиля.</summary>
    public async Task<Result<string, DomainError>> ExchangeAsync(string subjectToken,
        CancellationToken cancellationToken)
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
            return Result.Failure<string, DomainError>(CatalogApplicationErrors.ProductAccessDenied());
        }

        if (!response.IsSuccessStatusCode)
        {
            return Result.Failure<string, DomainError>(CatalogApplicationErrors.IdentityUnavailable());
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken),
            new JsonDocumentOptions { MaxDepth = 8 });
        var body = document.RootElement;
        if (body.ValueKind != JsonValueKind.Object
            || !body.TryGetProperty("issued_token_type", out var type) || !type.ValueEquals(AccessTokenType)
            || !body.TryGetProperty("access_token", out var token) || token.ValueKind != JsonValueKind.String
            || token.GetString() is not { Length: <= 16 * 1024 } accessToken
            || !HttpIdentityGateway.IsValidToken(accessToken))
        {
            return Result.Failure<string, DomainError>(CatalogApplicationErrors.IdentityUnavailable());
        }

        return Result.Success<string, DomainError>(accessToken);
    }
}
