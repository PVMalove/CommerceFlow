using System.IdentityModel.Tokens.Jwt;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Security.Identity.Abstractions;
using ProductsFlow.Security.Identity.Configuration;
using ProductsFlow.Security.Identity.Errors;

namespace ProductsFlow.Security.Identity.Tokens;

/// <summary>
/// Проверяет RS256 по ключам фиксированного JWKS endpoint, объединяя конкурентные обновления кэша.
/// </summary>
/// <param name="clients">Фабрика HTTP-клиента доверенного Identity.</param>
/// <param name="options">Проверенные параметры доверия и обновления ключей.</param>
/// <param name="clock">Часы срока действия токенов и кэша.</param>
public sealed class JwksAccessTokenVerifier(
    IHttpClientFactory clients,
    IOptions<IdentityTokenOptions> options,
    TimeProvider clock)
    : IAccessTokenVerifier, IDisposable
{
    private static readonly JwtSecurityTokenHandler Handler = new()
        { MapInboundClaims = false, MaximumTokenSizeInBytes = 16 * 1024 };

    private readonly SemaphoreSlim refresh = new(1, 1);
    private volatile KeySnapshot? snapshot;
    private long? lastUnknownRefresh;
    private long? lastFailedFetch;
    private int disposed;

    /// <inheritdoc />
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> отменён вызывающей стороной.</exception>
    public Task<Result<Guid, DomainError>> VerifyAsync(string token, CancellationToken cancellationToken = default) =>
        VerifyAsync(token, options.Value.Audience, null, null, cancellationToken);

    /// <summary>Проверяет токен с отдельной аудиторией для явно настроенного endpoint.</summary>
    public Task<Result<Guid, DomainError>> VerifyForAudienceAsync(string token, string audience,
        string? authorizedParty = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(audience);
        return VerifyAsync(token, audience, authorizedParty, null, cancellationToken);
    }

    /// <summary>Проверяет токен с отдельной аудиторией и белым списком доверенных клиентов (<c>azp</c>).</summary>
    public Task<Result<Guid, DomainError>> VerifyForAudienceAsync(string token, string audience,
        IReadOnlySet<string>? authorizedParties, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(audience);
        return VerifyAsync(token, audience, null, authorizedParties, cancellationToken);
    }

    private async Task<Result<Guid, DomainError>> VerifyAsync(string token, string? expectedAudience,
        string? authorizedParty, IReadOnlySet<string>? authorizedParties, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(token) || token.Length > 16 * 1024)
        {
            return Result.Failure<Guid, DomainError>(AuthenticationErrors.InvalidToken());
        }

        try
        {
            if (!Handler.CanReadToken(token))
            {
                return Result.Failure<Guid, DomainError>(AuthenticationErrors.InvalidToken());
            }

            var header = Handler.ReadJwtToken(token).Header;
            if (header.Alg != SecurityAlgorithms.RsaSha256 || string.IsNullOrEmpty(header.Kid) ||
                header.Kid.Length > 256)
            {
                return Result.Failure<Guid, DomainError>(AuthenticationErrors.InvalidToken());
            }

            var key = await ResolveAsync(header.Kid, cancellationToken);
            if (key is null)
            {
                return Result.Failure<Guid, DomainError>(AuthenticationErrors.InvalidToken());
            }

            var parameters = new TokenValidationParameters
            {
                RequireSignedTokens = true,
                RequireExpirationTime = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = key,
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                ValidateIssuer = true,
                ValidIssuer = options.Value.Issuer,
                ValidateAudience = true,
                RequireAudience = options.Value.UseKeycloak,
                AudienceValidator = (audiences, _, _) => MatchesAudience(audiences, expectedAudience),
                ValidateLifetime = true,
                ClockSkew = TimeSpan.Zero,
                LifetimeValidator = (notBefore, expires, _, _) => expires.HasValue
                                                                  && expires.Value > clock.GetUtcNow().UtcDateTime
                                                                  && (!notBefore.HasValue ||
                                                                      notBefore.Value <= clock.GetUtcNow().UtcDateTime),
                LogValidationExceptions = false
            };
            var principal = Handler.ValidateToken(token, parameters, out var validated);
            if (!TryReadUniqueId(principal, JwtRegisteredClaimNames.Sub, out var subject))
            {
                return Result.Failure<Guid, DomainError>(AuthenticationErrors.InvalidToken());
            }

            if (options.Value.UseKeycloak)
            {
                if (validated is not JwtSecurityToken access
                    || !IsKeycloakAccessToken(access, authorizedParty, authorizedParties)
                    || !TryReadUniqueId(principal, "pf_user_id", out subject))
                {
                    return Result.Failure<Guid, DomainError>(AuthenticationErrors.InvalidToken());
                }
            }

            if (validated is JwtSecurityToken jwt &&
                jwt.Payload.TryGetValue(JwtRegisteredClaimNames.Iat, out var issuedAt))
            {
                if (!long.TryParse(Convert.ToString(issuedAt, System.Globalization.CultureInfo.InvariantCulture),
                        out var seconds)
                    || seconds > clock.GetUtcNow().ToUnixTimeSeconds())
                {
                    return Result.Failure<Guid, DomainError>(AuthenticationErrors.InvalidToken());
                }
            }

            return Result.Success<Guid, DomainError>(subject);
        }
        catch (Exception exception) when (exception is SecurityTokenException or ArgumentException or FormatException)
        {
            return Result.Failure<Guid, DomainError>(AuthenticationErrors.InvalidToken());
        }
    }

    private bool MatchesAudience(IEnumerable<string> audiences, string? expected)
    {
        if (expected is null)
        {
            return !audiences.Any();
        }

        if (!options.Value.UseKeycloak)
        {
            return audiences.Contains(expected, StringComparer.Ordinal);
        }

        // Resource tokens are downscoped to one audience. Reject multi-purpose tokens.
        using var values = audiences.GetEnumerator();
        return values.MoveNext() && string.Equals(values.Current, expected, StringComparison.Ordinal)
                                 && !values.MoveNext();
    }

    private static bool IsKeycloakAccessToken(JwtSecurityToken jwt, string? authorizedParty,
        IReadOnlySet<string>? authorizedParties) =>
        jwt.Payload.TryGetValue("typ", out var type) && type is "Bearer"
                                                     && jwt.Payload.ContainsKey(JwtRegisteredClaimNames.Iat)
                                                     && jwt.Payload.TryGetValue(JwtRegisteredClaimNames.Jti,
                                                         out var id) && id is string { Length: > 0 }
                                                     && jwt.Payload.TryGetValue("azp", out var azp) && azp is string
                                                     {
                                                         Length: > 0
                                                     } client
                                                     && (authorizedParty is null || string.Equals(client,
                                                         authorizedParty, StringComparison.Ordinal))
                                                     && (authorizedParties is null ||
                                                         authorizedParties.Contains(client));

    private static bool TryReadUniqueId(System.Security.Claims.ClaimsPrincipal principal, string claim, out Guid id)
    {
        id = Guid.Empty;
        using var values = principal.FindAll(claim).GetEnumerator();
        return values.MoveNext() && Guid.TryParse(values.Current.Value, out id) &&
               id != Guid.Empty && !values.MoveNext();
    }

    private async Task<SecurityKey?> ResolveAsync(string kid, CancellationToken cancellationToken)
    {
        var current = this.snapshot;
        var now = clock.GetTimestamp();
        if (current is not null && clock.GetElapsedTime(current.LoadedAt, now) < options.Value.CacheLifetime &&
            current.Keys.TryGetValue(kid, out var known))
        {
            return known;
        }

        await this.refresh.WaitAsync(cancellationToken);
        try
        {
            current = this.snapshot;
            now = clock.GetTimestamp();
            var fresh = current is not null &&
                        clock.GetElapsedTime(current.LoadedAt, now) < options.Value.CacheLifetime;
            if (fresh && current!.Keys.TryGetValue(kid, out known))
            {
                return known;
            }

            if (this.lastFailedFetch is { } failed && clock.GetElapsedTime(failed, now) < options.Value.FailureBackoff)
            {
                return null;
            }

            if (fresh)
            {
                if (this.lastUnknownRefresh is { } previous &&
                    clock.GetElapsedTime(previous, now) < options.Value.UnknownKeyRefreshInterval)
                {
                    return null;
                }

                this.lastUnknownRefresh = now;
            }

            var keys = await FetchAsync(cancellationToken);
            if (keys is null)
            {
                this.lastFailedFetch = clock.GetTimestamp();
                return null;
            }

            this.lastFailedFetch = null;
            this.snapshot = new KeySnapshot(keys, clock.GetTimestamp());
            return keys.GetValueOrDefault(kid);
        }
        finally
        {
            this.refresh.Release();
        }
    }

    private async Task<IReadOnlyDictionary<string, SecurityKey>?> FetchAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var client = clients.CreateClient("IdentityJwks");
            var keysAddress = options.Value.UseKeycloak
                ? await ResolveKeycloakKeysAddressAsync(client, cancellationToken)
                : "/.well-known/jwks.json";
            if (keysAddress is null)
            {
                return null;
            }

            using var response = await client.GetAsync(keysAddress, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            var set = new JsonWebKeySet(Encoding.UTF8.GetString(body));
            var keys = new Dictionary<string, SecurityKey>(StringComparer.Ordinal);
            foreach (var key in set.Keys)
            {
                if (key.Kty != "RSA" || string.IsNullOrEmpty(key.N) || string.IsNullOrEmpty(key.E)
                    || key.KeySize < 2048 || string.IsNullOrEmpty(key.Kid)
                    || key.Use is not (null or "sig") || key.Alg is not (null or "RS256")
                    || (key.KeyOps.Count > 0 && !key.KeyOps.Contains("verify")))
                {
                    continue;
                }

                if (!keys.TryAdd(key.Kid,
                        new JsonWebKey
                            { Kty = "RSA", Kid = key.Kid, N = key.N, E = key.E, Alg = "RS256", Use = "sig" }))
                {
                    return null;
                }
            }

            return keys.Count > 0 ? keys : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException
                                              or ArgumentException or FormatException or SecurityTokenException
                                              or OperationCanceledException)
        {
            return null;
        }
    }

    private async Task<string?> ResolveKeycloakKeysAddressAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var issuer = options.Value.Issuer;
        using var response = await client.GetAsync(issuer + "/.well-known/openid-configuration", cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        using var metadata = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken),
            new JsonDocumentOptions { MaxDepth = 16 });
        var root = metadata.RootElement;
        var expected = issuer + "/protocol/openid-connect/certs";
        return root.ValueKind == JsonValueKind.Object
               && root.TryGetProperty("issuer", out var actualIssuer) && actualIssuer.ValueKind == JsonValueKind.String
               && actualIssuer.GetString() == issuer
               && root.TryGetProperty("jwks_uri", out var jwks) && jwks.ValueKind == JsonValueKind.String
               && jwks.GetString() == expected
            ? expected
            : null;
    }

    /// <summary>
    /// Освобождает блокировку обновления ключей при завершении DI-контейнера.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref this.disposed, 1) == 0)
        {
            this.refresh.Dispose();
        }
    }

    private sealed record KeySnapshot(IReadOnlyDictionary<string, SecurityKey> Keys, long LoadedAt);
}
