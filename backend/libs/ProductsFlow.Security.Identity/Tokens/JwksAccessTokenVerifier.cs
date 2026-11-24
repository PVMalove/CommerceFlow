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
    private readonly SemaphoreSlim refresh = new(1, 1);
    private volatile KeySnapshot? snapshot;
    private long? lastUnknownRefresh;
    private long? lastFailedFetch;

    /// <inheritdoc />
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> отменён вызывающей стороной.</exception>
    public async Task<Result<Guid, DomainError>> VerifyAsync(string token,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(token) || token.Length > 16 * 1024)
        {
            return Result.Failure<Guid, DomainError>(AuthenticationErrors.InvalidToken());
        }

        try
        {
            var handler = new JwtSecurityTokenHandler { MapInboundClaims = false, MaximumTokenSizeInBytes = 16 * 1024 };
            if (!handler.CanReadToken(token))
            {
                return Result.Failure<Guid, DomainError>(AuthenticationErrors.InvalidToken());
            }

            var header = handler.ReadJwtToken(token).Header;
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
                RequireAudience = false,
                AudienceValidator = (audiences, _, _) => options.Value.Audience is { } expected
                    ? audiences.Contains(expected, StringComparer.Ordinal)
                    : !audiences.Any(),
                ValidateLifetime = true,
                ClockSkew = TimeSpan.Zero,
                LifetimeValidator = (notBefore, expires, _, _) => expires.HasValue
                                                                  && expires.Value > clock.GetUtcNow().UtcDateTime
                                                                  && (!notBefore.HasValue ||
                                                                      notBefore.Value <= clock.GetUtcNow().UtcDateTime),
                LogValidationExceptions = false
            };
            var principal = handler.ValidateToken(token, parameters, out var validated);
            var subjects = principal.FindAll(JwtRegisteredClaimNames.Sub).ToArray();
            if (subjects.Length != 1 || !Guid.TryParse(subjects[0].Value, out var subject) || subject == Guid.Empty)
            {
                return Result.Failure<Guid, DomainError>(AuthenticationErrors.InvalidToken());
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
            using var response = await client.GetAsync("/.well-known/jwks.json", cancellationToken);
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

    /// <summary>
    /// Освобождает блокировку обновления ключей при завершении DI-контейнера.
    /// </summary>
    public void Dispose() => this.refresh.Dispose();

    private sealed record KeySnapshot(IReadOnlyDictionary<string, SecurityKey> Keys, long LoadedAt);
}
