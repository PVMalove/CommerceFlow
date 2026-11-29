using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Storefront.Application.Abstractions;
using ProductsFlow.Storefront.Application.Errors;
using ProductsFlow.Kernel.Platform.Resilience;

namespace ProductsFlow.Storefront.Infrastructure.Auth;

/// <summary>
/// Реализация Keycloak Standard Token Exchange V2 (<c>RFC 8693</c>) с Single-Flight дедупликацией
/// и кэшированием делегированных токенов в памяти по ключу <c>SHA-256(subject_token) + audience + scope</c>
/// со сроком жизни <c>min(sourceExp, targetExp) - safetySkew</c>.
/// </summary>
public sealed class KeycloakBffTokenExchangeClient(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<BffKeycloakOptions> optionsMonitor,
    TimeProvider clock,
    ILogger<KeycloakBffTokenExchangeClient> logger)
    : IBffTokenExchangeClient
{
    /// <summary>Имя именованного <see cref="HttpClient"/> для обмена токенов Keycloak.</summary>
    public const string HttpClientName = "BffKeycloakTokenExchange";

    private const string TokenExchangeGrantType = "urn:ietf:params:oauth:grant-type:token-exchange";
    private const string AccessTokenType = "urn:ietf:params:oauth:token-type:access_token";

    private readonly ConcurrentDictionary<string, BffTokenExchangeResult> cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<BffOutcome<BffTokenExchangeResult>>>> inflight = new(StringComparer.Ordinal);
    private readonly ProductsFlowCircuitBreaker circuitBreaker = new("bff-keycloak-token-exchange", 5, TimeSpan.FromSeconds(15), clock);

    /// <inheritdoc />
    public async Task<BffOutcome<BffTokenExchangeResult>> ExchangeAsync(
        string subjectToken,
        string targetAudience,
        string targetScope,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(subjectToken))
        {
            return BffOutcome<BffTokenExchangeResult>.Failure(BffErrors.Unauthenticated());
        }

        var options = optionsMonitor.CurrentValue;
        var skew = TimeSpan.FromSeconds(Math.Max(1, options.TokenCacheSafetySkewSeconds));
        var now = clock.GetUtcNow();
        var cacheKey = BuildCacheKey(subjectToken, targetAudience, targetScope);

        if (cache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAtUtc - skew > now)
        {
            return BffOutcome<BffTokenExchangeResult>.Success(cached);
        }

        var lazyTask = inflight.GetOrAdd(
            cacheKey,
            _ => new Lazy<Task<BffOutcome<BffTokenExchangeResult>>>(
                () => ExchangeSingleFlightAsync(cacheKey, subjectToken, targetAudience, targetScope, options, skew, cancellationToken),
                LazyThreadSafetyMode.ExecutionAndPublication));

        try
        {
            return await lazyTask.Value;
        }
        finally
        {
            inflight.TryRemove(new KeyValuePair<string, Lazy<Task<BffOutcome<BffTokenExchangeResult>>>>(cacheKey, lazyTask));
        }
    }

    private async Task<BffOutcome<BffTokenExchangeResult>> ExchangeSingleFlightAsync(
        string cacheKey,
        string subjectToken,
        string targetAudience,
        string targetScope,
        BffKeycloakOptions options,
        TimeSpan skew,
        CancellationToken cancellationToken)
    {
        if (!circuitBreaker.TryAcquire())
        {
            return BffOutcome<BffTokenExchangeResult>.Failure(
                BffErrors.UpstreamUnavailable("Служба аутентификации временно недоступна."));
        }

        var tokenEndpoint = $"{options.Authority.TrimEnd('/')}/protocol/openid-connect/token";
        var formValues = new List<KeyValuePair<string, string>>
        {
            new("grant_type", TokenExchangeGrantType),
            new("client_id", options.BffClientId),
            new("subject_token", subjectToken),
            new("subject_token_type", AccessTokenType),
            new("requested_token_type", AccessTokenType),
            new("audience", targetAudience)
        };

        if (!string.IsNullOrWhiteSpace(options.BffClientSecret))
        {
            formValues.Add(new("client_secret", options.BffClientSecret));
        }

        if (!string.IsNullOrWhiteSpace(targetScope))
        {
            formValues.Add(new("scope", targetScope));
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint)
        {
            Content = new FormUrlEncodedContent(formValues)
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
                    circuitBreaker.RecordFailure();
                    return BffOutcome<BffTokenExchangeResult>.Failure(
                        BffErrors.UpstreamUnavailable("Служба аутентификации временно недоступна."));
                }

                circuitBreaker.RecordSuccess();
                if (status is 400 or 401)
                {
                    return BffOutcome<BffTokenExchangeResult>.Failure(BffErrors.Unauthenticated());
                }

                return BffOutcome<BffTokenExchangeResult>.Failure(BffErrors.Forbidden());
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token);
            var root = document.RootElement;
            if (!root.TryGetProperty("access_token", out var tokenProp)
                || tokenProp.GetString() is not { Length: > 0 } delegatedToken)
            {
                circuitBreaker.RecordFailure();
                return BffOutcome<BffTokenExchangeResult>.Failure(BffErrors.BadGateway());
            }

            var now = clock.GetUtcNow();
            var expiresInSeconds = root.TryGetProperty("expires_in", out var expProp) && expProp.TryGetInt64(out var secs) && secs > 0
                ? secs
                : 60L;

            var targetExp = TryReadJwtExpiry(delegatedToken) ?? now.AddSeconds(expiresInSeconds);
            var sourceExp = TryReadJwtExpiry(subjectToken);
            var effectiveExp = sourceExp.HasValue && sourceExp.Value < targetExp ? sourceExp.Value : targetExp;

            var result = new BffTokenExchangeResult(delegatedToken, effectiveExp);
            if (effectiveExp - skew > now)
            {
                PruneIfOversized(now);
                cache[cacheKey] = result;
            }

            circuitBreaker.RecordSuccess();
            return BffOutcome<BffTokenExchangeResult>.Success(result);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            circuitBreaker.RecordFailure();
            return BffOutcome<BffTokenExchangeResult>.Failure(BffErrors.UpstreamTimeout());
        }
        catch (HttpRequestException ex)
        {
            circuitBreaker.RecordFailure();
            logger.LogWarning(ex, "Keycloak Token Exchange V2 failed for audience {TargetAudience}.", targetAudience);
            return BffOutcome<BffTokenExchangeResult>.Failure(BffErrors.UpstreamUnavailable());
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

    private static DateTimeOffset? TryReadJwtExpiry(string token)
    {
        try
        {
            var handler = new JwtSecurityTokenHandler();
            if (!handler.CanReadToken(token))
            {
                return null;
            }

            var jwt = handler.ReadJwtToken(token);
            return jwt.ValidTo == DateTime.MinValue
                ? null
                : new DateTimeOffset(DateTime.SpecifyKind(jwt.ValidTo, DateTimeKind.Utc));
        }
        catch
        {
            return null;
        }
    }

    private static string BuildCacheKey(string subjectToken, string targetAudience, string targetScope)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(subjectToken)));
        return $"{hash}|{targetAudience}|{targetScope}";
    }
}
