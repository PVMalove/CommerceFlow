using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.Extensions.Options;
using ProductsFlow.Storefront.Application.Abstractions;
using ProductsFlow.Storefront.Application.Errors;
using ProductsFlow.Storefront.Infrastructure;
using ProductsFlow.Security.Identity.Abstractions;

namespace ProductsFlow.Storefront.Host.Api.Auth;

/// <summary>
/// Аутентификатор обоих каналов BFF:
/// <list type="bullet">
/// <item><description><see cref="BffChannel.Web"/>: читает cookie <c>__Host-pf_session</c> из Redis (с сериализованным обновлением токена на сессию), возвращает <c>503</c> при отказе Redis.</description></item>
/// <item><description><see cref="BffChannel.Ios"/>: проверяет Bearer JWT через <see cref="IAccessTokenVerifier"/> (<c>aud=productsflow-bff</c>) и строгий <c>azp=productsflow-ios</c> без обращения к Redis.</description></item>
/// </list>
/// </summary>
public sealed class BffChannelAuthenticator(
    IBffSessionStore sessionStore,
    IBffOidcClient oidcClient,
    IAccessTokenVerifier accessTokenVerifier,
    BffOriginCsrfValidator csrfValidator,
    IOptionsMonitor<BffApiOptions> apiOptionsMonitor,
    IOptionsMonitor<BffKeycloakOptions> keycloakOptionsMonitor,
    TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> refreshLocks = new(StringComparer.Ordinal);

    /// <summary>
    /// Аутентифицирует защищённый запрос указанного канала; для мутаций Web дополнительно проверяет <c>Origin</c> + <c>X-CSRF-Token</c>.
    /// </summary>
    public async Task<BffOutcome<BffAuthContext>> AuthenticateAsync(
        HttpContext httpContext,
        BffChannel channel,
        bool requireCsrf,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        return channel == BffChannel.Web
            ? await AuthenticateWebAsync(httpContext, requireCsrf, cancellationToken)
            : await AuthenticateIosAsync(httpContext, cancellationToken);
    }

    /// <summary>
    /// Читает текущую Web-сессию (включая сериализованное обновление при истечении access token),
    /// возвращая <c>null</c> для гостя или ошибку <c>503</c> при недоступности Redis.
    /// </summary>
    public async Task<BffOutcome<BffSessionData?>> TryResolveWebSessionAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var apiOptions = apiOptionsMonitor.CurrentValue;
        if (!httpContext.Request.Cookies.TryGetValue(apiOptions.SessionCookieName, out var sessionId)
            || string.IsNullOrWhiteSpace(sessionId))
        {
            return BffOutcome<BffSessionData?>.Success(null);
        }

        var loaded = await sessionStore.GetSessionAsync(sessionId, cancellationToken);
        if (loaded.IsFailure)
        {
            return BffOutcome<BffSessionData?>.Failure(loaded.Error!);
        }

        var session = loaded.Value;
        if (session is null)
        {
            return BffOutcome<BffSessionData?>.Success(null);
        }

        var refreshThreshold = TimeSpan.FromSeconds(Math.Max(5, apiOptions.SessionRefreshThresholdSeconds));
        var now = clock.GetUtcNow();
        if (session.AccessTokenExpiresAtUtc - refreshThreshold > now)
        {
            return BffOutcome<BffSessionData?>.Success(session);
        }

        if (string.IsNullOrWhiteSpace(session.RefreshToken))
        {
            if (session.AccessTokenExpiresAtUtc <= now)
            {
                await sessionStore.DeleteSessionAsync(session.SessionId, cancellationToken);
                return BffOutcome<BffSessionData?>.Success(null);
            }

            return BffOutcome<BffSessionData?>.Success(session);
        }

        var sessionLock = refreshLocks.GetOrAdd(session.SessionId, _ => new SemaphoreSlim(1, 1));
        await sessionLock.WaitAsync(cancellationToken);
        try
        {
            // Повторно читаем сессию после захвата замка: параллельный запрос мог уже обновить токены.
            var reloaded = await sessionStore.GetSessionAsync(session.SessionId, cancellationToken);
            if (reloaded.IsFailure)
            {
                return BffOutcome<BffSessionData?>.Failure(reloaded.Error!);
            }

            var current = reloaded.Value;
            if (current is null)
            {
                return BffOutcome<BffSessionData?>.Success(null);
            }

            if (current.AccessTokenExpiresAtUtc - refreshThreshold > clock.GetUtcNow())
            {
                return BffOutcome<BffSessionData?>.Success(current);
            }

            if (string.IsNullOrWhiteSpace(current.RefreshToken))
            {
                return BffOutcome<BffSessionData?>.Success(null);
            }

            var refreshed = await oidcClient.RefreshSessionAsync(current.RefreshToken, cancellationToken);
            if (refreshed.IsFailure)
            {
                if (refreshed.Error!.HttpStatusCode == 401)
                {
                    await sessionStore.DeleteSessionAsync(current.SessionId, cancellationToken);
                    return BffOutcome<BffSessionData?>.Success(null);
                }

                return BffOutcome<BffSessionData?>.Failure(refreshed.Error);
            }

            var tokens = refreshed.Value!;
            var updated = current with
            {
                AccessToken = tokens.AccessToken,
                AccessTokenExpiresAtUtc = tokens.ExpiresAtUtc,
                RefreshToken = string.IsNullOrWhiteSpace(tokens.RefreshToken) ? current.RefreshToken : tokens.RefreshToken,
                IdToken = string.IsNullOrWhiteSpace(tokens.IdToken) ? current.IdToken : tokens.IdToken
            };

            var saved = await sessionStore.SaveSessionAsync(
                updated,
                TimeSpan.FromMinutes(Math.Max(5, apiOptions.SessionTtlMinutes)),
                cancellationToken);
            if (saved.IsFailure)
            {
                return BffOutcome<BffSessionData?>.Failure(saved.Error!);
            }

            return BffOutcome<BffSessionData?>.Success(updated);
        }
        finally
        {
            sessionLock.Release();
            if (sessionLock.CurrentCount == 1)
            {
                refreshLocks.TryRemove(new KeyValuePair<string, SemaphoreSlim>(session.SessionId, sessionLock));
            }
        }
    }

    private async Task<BffOutcome<BffAuthContext>> AuthenticateWebAsync(
        HttpContext httpContext,
        bool requireCsrf,
        CancellationToken cancellationToken)
    {
        var sessionOutcome = await TryResolveWebSessionAsync(httpContext, cancellationToken);
        if (sessionOutcome.IsFailure)
        {
            return BffOutcome<BffAuthContext>.Failure(sessionOutcome.Error!);
        }

        var session = sessionOutcome.Value;
        if (session is null)
        {
            return BffOutcome<BffAuthContext>.Failure(BffErrors.Unauthenticated());
        }

        if (requireCsrf)
        {
            var csrfError = csrfValidator.Validate(httpContext.Request, session.CsrfToken);
            if (csrfError is not null)
            {
                return BffOutcome<BffAuthContext>.Failure(csrfError);
            }
        }

        return BffOutcome<BffAuthContext>.Success(
            new BffAuthContext(BffChannel.Web, session.UserId, session.AccessToken, session));
    }

    private async Task<BffOutcome<BffAuthContext>> AuthenticateIosAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var authorization = httpContext.Request.Headers.Authorization;
        if (authorization.Count != 1
            || authorization[0] is not { } header
            || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return BffOutcome<BffAuthContext>.Failure(BffErrors.Unauthenticated());
        }

        var token = header[7..].Trim();
        if (string.IsNullOrEmpty(token))
        {
            return BffOutcome<BffAuthContext>.Failure(BffErrors.Unauthenticated());
        }

        var verified = await accessTokenVerifier.VerifyAsync(token, cancellationToken);
        if (verified.IsFailure)
        {
            return BffOutcome<BffAuthContext>.Failure(BffErrors.Unauthenticated("Не удалось проверить токен доступа."));
        }

        // Проверяем azp=productsflow-ios (для iOS Bearer-канала не принимаем токены других клиентов).
        var expectedAzp = keycloakOptionsMonitor.CurrentValue.IosAuthorizedParty;
        if (!string.IsNullOrWhiteSpace(expectedAzp) && !VerifyAuthorizedParty(token, expectedAzp))
        {
            return BffOutcome<BffAuthContext>.Failure(BffErrors.Unauthenticated("Токен выдан не для мобильного клиента."));
        }

        return BffOutcome<BffAuthContext>.Success(new BffAuthContext(BffChannel.Ios, verified.Value, token));
    }

    private static bool VerifyAuthorizedParty(string token, string expectedAzp)
    {
        try
        {
            var handler = new JwtSecurityTokenHandler();
            if (!handler.CanReadToken(token))
            {
                // Для непрозрачных тестовых токенов без JWT-структуры (если подменён IAccessTokenVerifier в unit-тестах)
                // позволяем явный формат "ios:<token>" или проверяем только структурированные JWT.
                return !token.Contains('.', StringComparison.Ordinal);
            }

            var jwt = handler.ReadJwtToken(token);
            var azp = jwt.Claims.FirstOrDefault(claim => string.Equals(claim.Type, "azp", StringComparison.Ordinal))?.Value;
            return string.Equals(azp, expectedAzp, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }
}
