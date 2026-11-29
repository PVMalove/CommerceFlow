using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Resilience;
using ProductsFlow.Order.Application.Checkout;

namespace ProductsFlow.Order.CatalogClient;

/// <summary>
/// Реализует Keycloak Standard Token Exchange V2 (<c>order-api → checkout-quote / aud=catalog-checkout</c>)
/// с Single-Flight дедупликацией, кэшированием по <c>SHA-256(subject_token)</c> и Circuit Breaker.
/// При <see cref="OrderCatalogTokenExchangeOptions.Enabled"/> = <c>false</c> прозрачно возвращает исходный токен.
/// </summary>
public sealed class KeycloakOrderCatalogTokenProvider(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<OrderCatalogTokenExchangeOptions> optionsMonitor,
    TimeProvider clock,
    ILogger<KeycloakOrderCatalogTokenProvider> logger)
    : IOrderCatalogTokenProvider
{
    /// <summary>Имя именованного <see cref="HttpClient"/> для обмена токенов Order → Catalog.</summary>
    public const string HttpClientName = "OrderCatalogTokenExchange";

    private const string TokenExchangeGrantType = "urn:ietf:params:oauth:grant-type:token-exchange";
    private const string AccessTokenType = "urn:ietf:params:oauth:token-type:access_token";

    private readonly ConcurrentDictionary<string, CachedToken> cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<Result<string, DomainError>>>> inflight = new(StringComparer.Ordinal);
    private readonly ProductsFlowCircuitBreaker circuitBreaker = new("order-keycloak-token-exchange", 5, TimeSpan.FromSeconds(15), clock);

    /// <inheritdoc />
    public async Task<Result<string, DomainError>> ResolveCatalogTokenAsync(
        string incomingBearerToken,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!HttpCheckoutQuoteProvider.IsValidToken(incomingBearerToken))
        {
            return Result.Failure<string, DomainError>(CheckoutErrors.CatalogUnavailable());
        }

        var options = optionsMonitor.CurrentValue;
        if (!options.Enabled)
        {
            return Result.Success<string, DomainError>(incomingBearerToken);
        }

        if (string.IsNullOrWhiteSpace(options.Authority))
        {
            return Result.Failure<string, DomainError>(CheckoutErrors.CatalogUnavailable());
        }

        var skew = TimeSpan.FromSeconds(Math.Max(1, options.CacheSafetySkewSeconds));
        var now = clock.GetUtcNow();
        var cacheKey = BuildCacheKey(incomingBearerToken, options.TargetAudience, options.TargetScope);

        if (cache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAtUtc - skew > now)
        {
            return Result.Success<string, DomainError>(cached.Token);
        }

        var lazyTask = inflight.GetOrAdd(
            cacheKey,
            _ => new Lazy<Task<Result<string, DomainError>>>(
                () => ExchangeSingleFlightAsync(cacheKey, incomingBearerToken, options, skew, cancellationToken),
                LazyThreadSafetyMode.ExecutionAndPublication));

        try
        {
            return await lazyTask.Value;
        }
        finally
        {
            inflight.TryRemove(new KeyValuePair<string, Lazy<Task<Result<string, DomainError>>>>(cacheKey, lazyTask));
        }
    }

    private async Task<Result<string, DomainError>> ExchangeSingleFlightAsync(
        string cacheKey,
        string subjectToken,
        OrderCatalogTokenExchangeOptions options,
        TimeSpan skew,
        CancellationToken cancellationToken)
    {
        if (!circuitBreaker.TryAcquire())
        {
            return Result.Failure<string, DomainError>(CheckoutErrors.CatalogUnavailable());
        }

        var tokenEndpoint = $"{options.Authority!.TrimEnd('/')}/protocol/openid-connect/token";
        var formValues = new List<KeyValuePair<string, string>>
        {
            new("grant_type", TokenExchangeGrantType),
            new("client_id", options.ClientId),
            new("subject_token", subjectToken),
            new("subject_token_type", AccessTokenType),
            new("requested_token_type", AccessTokenType),
            new("audience", options.TargetAudience),
            new("scope", options.TargetScope)
        };

        if (!string.IsNullOrWhiteSpace(options.ClientSecret))
        {
            formValues.Add(new("client_secret", options.ClientSecret));
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint)
        {
            Content = new FormUrlEncodedContent(formValues)
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, options.TimeoutSeconds)));

        try
        {
            var httpClient = httpClientFactory.CreateClient(HttpClientName);
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode >= 500)
                {
                    circuitBreaker.RecordFailure();
                }
                else
                {
                    circuitBreaker.RecordSuccess();
                }

                return Result.Failure<string, DomainError>(CheckoutErrors.CatalogUnavailable());
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token);
            var root = document.RootElement;
            if (!root.TryGetProperty("access_token", out var tokenProp)
                || tokenProp.GetString() is not { Length: > 0 } delegatedToken
                || !HttpCheckoutQuoteProvider.IsValidToken(delegatedToken))
            {
                circuitBreaker.RecordFailure();
                return Result.Failure<string, DomainError>(CheckoutErrors.CatalogUnavailable());
            }

            var now = clock.GetUtcNow();
            var expiresIn = root.TryGetProperty("expires_in", out var expProp) && expProp.TryGetInt64(out var secs) && secs > 0
                ? secs
                : 60L;

            var targetExp = TryReadJwtExpClaim(delegatedToken) ?? now.AddSeconds(expiresIn);
            var sourceExp = TryReadJwtExpClaim(subjectToken);
            var effectiveExp = sourceExp.HasValue && sourceExp.Value < targetExp ? sourceExp.Value : targetExp;

            if (effectiveExp - skew > now)
            {
                PruneIfOversized(now);
                cache[cacheKey] = new CachedToken(delegatedToken, effectiveExp);
            }

            circuitBreaker.RecordSuccess();
            return Result.Success<string, DomainError>(delegatedToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            circuitBreaker.RecordFailure();
            logger.LogWarning(ex, "Order→Catalog Token Exchange V2 failed for audience {Audience}.", options.TargetAudience);
            return Result.Failure<string, DomainError>(CheckoutErrors.CatalogUnavailable());
        }
    }

    private void PruneIfOversized(DateTimeOffset now)
    {
        if (cache.Count < 4096)
        {
            return;
        }

        foreach (var pair in cache)
        {
            if (pair.Value.ExpiresAtUtc <= now)
            {
                cache.TryRemove(pair.Key, out _);
            }
        }
    }

    private static DateTimeOffset? TryReadJwtExpClaim(string token)
    {
        var firstDot = token.IndexOf('.');
        if (firstDot <= 0)
        {
            return null;
        }

        var secondDot = token.IndexOf('.', firstDot + 1);
        if (secondDot <= firstDot + 1)
        {
            return null;
        }

        try
        {
            var payload = token[(firstDot + 1)..secondDot]
                .Replace('-', '+')
                .Replace('_', '/');
            var padding = payload.Length % 4;
            if (padding > 0)
            {
                payload += new string('=', 4 - padding);
            }

            var bytes = Convert.FromBase64String(payload);
            using var doc = JsonDocument.Parse(bytes);
            if (doc.RootElement.TryGetProperty("exp", out var expProp) && expProp.TryGetInt64(out var expUnix))
            {
                return DateTimeOffset.FromUnixTimeSeconds(expUnix);
            }
        }
        catch
        {
            // Нестандартный или непрозрачный токен — используем expires_in.
        }

        return null;
    }

    private static string BuildCacheKey(string subjectToken, string audience, string scope)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(subjectToken)));
        return $"{hash}|{audience}|{scope}";
    }

    private sealed record CachedToken(string Token, DateTimeOffset ExpiresAtUtc);
}
