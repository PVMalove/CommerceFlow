using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Storefront.Application.Abstractions;
using ProductsFlow.Storefront.Application.Errors;
using ProductsFlow.Security.Identity.Abstractions;

namespace ProductsFlow.Storefront.Infrastructure.Auth;

/// <summary>
/// Клиент OIDC Authorization Code + PKCE S256 для Web-канала BFF (<c>productsflow-web</c>):
/// построение URL авторизации, обмен кода на токены с проверкой <c>nonce</c>, обновление и отзыв сессии.
/// </summary>
public sealed class KeycloakWebOidcClient(
    IHttpClientFactory httpClientFactory,
    IAccessTokenVerifier accessTokenVerifier,
    IOptionsMonitor<BffKeycloakOptions> optionsMonitor,
    TimeProvider clock,
    ILogger<KeycloakWebOidcClient> logger)
    : IBffOidcClient
{
    /// <summary>Имя именованного <see cref="HttpClient"/> для OIDC-вызовов Web-канала.</summary>
    public const string HttpClientName = "BffKeycloakWebOidc";

    /// <inheritdoc />
    public Uri BuildAuthorizationUrl(string state, string nonce, string codeChallenge)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(nonce);
        ArgumentException.ThrowIfNullOrWhiteSpace(codeChallenge);

        var options = optionsMonitor.CurrentValue;
        var baseAuthority = string.IsNullOrWhiteSpace(options.PublicAuthority)
            ? options.Authority
            : options.PublicAuthority;
        var authEndpoint = $"{baseAuthority.TrimEnd('/')}/protocol/openid-connect/auth";

        var query = string.Join(
            "&",
            $"response_type=code",
            $"client_id={Uri.EscapeDataString(options.WebClientId)}",
            $"state={Uri.EscapeDataString(state)}",
            $"nonce={Uri.EscapeDataString(nonce)}",
            $"redirect_uri={Uri.EscapeDataString(options.WebRedirectUri)}",
            $"code_challenge={Uri.EscapeDataString(codeChallenge)}",
            $"code_challenge_method=S256",
            $"scope=openid");

        return new Uri($"{authEndpoint}?{query}", UriKind.Absolute);
    }

    /// <inheritdoc />
    public Task<BffOutcome<BffOidcTokenResponse>> ExchangeAuthorizationCodeAsync(
        string code,
        string codeVerifier,
        string expectedNonce,
        CancellationToken cancellationToken)
    {
        var options = optionsMonitor.CurrentValue;
        var form = new List<KeyValuePair<string, string>>
        {
            new("grant_type", "authorization_code"),
            new("client_id", options.WebClientId),
            new("code", code),
            new("redirect_uri", options.WebRedirectUri),
            new("code_verifier", codeVerifier)
        };

        if (!string.IsNullOrWhiteSpace(options.WebClientSecret))
        {
            form.Add(new("client_secret", options.WebClientSecret));
        }

        return ExecuteTokenRequestAsync(form, expectedNonce, options, cancellationToken);
    }

    /// <inheritdoc />
    public Task<BffOutcome<BffOidcTokenResponse>> RefreshSessionAsync(
        string refreshToken,
        CancellationToken cancellationToken)
    {
        var options = optionsMonitor.CurrentValue;
        var form = new List<KeyValuePair<string, string>>
        {
            new("grant_type", "refresh_token"),
            new("client_id", options.WebClientId),
            new("refresh_token", refreshToken)
        };

        if (!string.IsNullOrWhiteSpace(options.WebClientSecret))
        {
            form.Add(new("client_secret", options.WebClientSecret));
        }

        return ExecuteTokenRequestAsync(form, expectedNonce: null, options, cancellationToken);
    }

    /// <inheritdoc />
    public async Task RevokeSessionAsync(string? refreshToken, string? idToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return;
        }

        var options = optionsMonitor.CurrentValue;
        var logoutEndpoint = $"{options.Authority.TrimEnd('/')}/protocol/openid-connect/logout";
        var form = new List<KeyValuePair<string, string>>
        {
            new("client_id", options.WebClientId),
            new("refresh_token", refreshToken)
        };

        if (!string.IsNullOrWhiteSpace(options.WebClientSecret))
        {
            form.Add(new("client_secret", options.WebClientSecret));
        }

        if (!string.IsNullOrWhiteSpace(idToken))
        {
            form.Add(new("id_token_hint", idToken));
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, logoutEndpoint)
        {
            Content = new FormUrlEncodedContent(form)
        };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(100, options.HttpTimeoutMs)));

        try
        {
            var httpClient = httpClientFactory.CreateClient(HttpClientName);
            using var _ = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Best-effort Keycloak backchannel logout failed.");
        }
    }

    private async Task<BffOutcome<BffOidcTokenResponse>> ExecuteTokenRequestAsync(
        List<KeyValuePair<string, string>> form,
        string? expectedNonce,
        BffKeycloakOptions options,
        CancellationToken cancellationToken)
    {
        var tokenEndpoint = $"{options.Authority.TrimEnd('/')}/protocol/openid-connect/token";
        using var request = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint)
        {
            Content = new FormUrlEncodedContent(form)
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(100, options.HttpTimeoutMs)));

        try
        {
            var httpClient = httpClientFactory.CreateClient(HttpClientName);
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                if (status >= 500)
                {
                    return BffOutcome<BffOidcTokenResponse>.Failure(BffErrors.UpstreamUnavailable());
                }

                return expectedNonce is not null
                    ? BffOutcome<BffOidcTokenResponse>.Failure(BffErrors.InvalidOidcCallback())
                    : BffOutcome<BffOidcTokenResponse>.Failure(BffErrors.Unauthenticated());
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token);
            var root = document.RootElement;

            if (!root.TryGetProperty("access_token", out var accessProp)
                || accessProp.GetString() is not { Length: > 0 } accessToken)
            {
                return BffOutcome<BffOidcTokenResponse>.Failure(BffErrors.BadGateway());
            }

            var idToken = root.TryGetProperty("id_token", out var idProp) ? idProp.GetString() : null;
            if (expectedNonce is not null && !ValidateIdTokenNonce(idToken, expectedNonce))
            {
                return BffOutcome<BffOidcTokenResponse>.Failure(BffErrors.InvalidOidcCallback());
            }

            var verified = await accessTokenVerifier.VerifyAsync(accessToken, cts.Token);
            if (verified.IsFailure)
            {
                return expectedNonce is not null
                    ? BffOutcome<BffOidcTokenResponse>.Failure(BffErrors.InvalidOidcCallback())
                    : BffOutcome<BffOidcTokenResponse>.Failure(BffErrors.Unauthenticated());
            }

            var now = clock.GetUtcNow();
            var expiresIn = root.TryGetProperty("expires_in", out var expProp) && expProp.TryGetInt64(out var secs) && secs > 0
                ? secs
                : 180L;
            var refreshToken = root.TryGetProperty("refresh_token", out var refreshProp) ? refreshProp.GetString() : null;

            return BffOutcome<BffOidcTokenResponse>.Success(
                new BffOidcTokenResponse(verified.Value, accessToken, now.AddSeconds(expiresIn), refreshToken, idToken));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return BffOutcome<BffOidcTokenResponse>.Failure(BffErrors.UpstreamTimeout());
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Keycloak OIDC token endpoint request failed.");
            return BffOutcome<BffOidcTokenResponse>.Failure(BffErrors.UpstreamUnavailable());
        }
    }

    private static bool ValidateIdTokenNonce(string? idToken, string expectedNonce)
    {
        if (string.IsNullOrWhiteSpace(idToken))
        {
            return false;
        }

        try
        {
            var handler = new JwtSecurityTokenHandler();
            if (!handler.CanReadToken(idToken))
            {
                return false;
            }

            var jwt = handler.ReadJwtToken(idToken);
            var actualNonce = jwt.Claims.FirstOrDefault(claim => string.Equals(claim.Type, "nonce", StringComparison.Ordinal))?.Value;
            return !string.IsNullOrEmpty(actualNonce)
                   && CryptographicOperations.FixedTimeEquals(
                       System.Text.Encoding.UTF8.GetBytes(actualNonce),
                       System.Text.Encoding.UTF8.GetBytes(expectedNonce));
        }
        catch
        {
            return false;
        }
    }
}
