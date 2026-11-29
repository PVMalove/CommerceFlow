using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using ProductsFlow.Storefront.Application.Abstractions;
using ProductsFlow.Storefront.Application.Dtos;
using ProductsFlow.Storefront.Application.Errors;
using ProductsFlow.Storefront.Host.Api.Auth;
using ProductsFlow.Storefront.Host.Api.Http;

namespace ProductsFlow.Storefront.Host.Api.Endpoints;

/// <summary>
/// Маршруты аутентификации браузерного Web-канала (<c>/api/web/v1/auth/*</c>):
/// <c>GET /auth/login</c>, <c>GET /auth/callback</c>, <c>GET /auth/session</c> и <c>POST /auth/logout</c>.
/// </summary>
public static class BffWebAuthEndpoints
{
    /// <summary>Регистрирует 4 маршрута Web OIDC/сессии под группой <c>/api/web/v1</c>.</summary>
    public static RouteGroupBuilder MapBffWebAuthEndpoints(this RouteGroupBuilder webGroup)
    {
        ArgumentNullException.ThrowIfNull(webGroup);

        webGroup.MapGet("/auth/login", BeginWebLoginAsync)
            .WithName("BeginWebLogin");

        webGroup.MapGet("/auth/callback", CompleteWebLoginAsync)
            .WithName("CompleteWebLogin");

        webGroup.MapGet("/auth/session", GetWebSessionAsync)
            .WithName("GetWebSession");

        webGroup.MapPost("/auth/logout", EndWebSessionAsync)
            .WithName("EndWebSession");

        return webGroup;
    }

    private static async Task<IResult> BeginWebLoginAsync(
        HttpContext context,
        IBffSessionStore sessionStore,
        IBffOidcClient oidcClient,
        IOptionsMonitor<BffApiOptions> optionsMonitor,
        BffHttpResults results,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        BffHttpResults.ApplyNoStore(context, noStore: true);

        var rawReturnTo = context.Request.Query["return_to"].ToString();
        var returnTo = string.IsNullOrEmpty(rawReturnTo) ? "/" : rawReturnTo;
        if (!IsSafeRelativeReturnTo(returnTo))
        {
            return results.Failure(
                context,
                BffErrors.InvalidQuery(
                    "Параметр return_to должен быть безопасным относительным путём.",
                    [new BffErrorDetail("return_to", "invalid_return_to", "Допускается только относительный путь, начинающийся с /.")]),
                BffChannel.Web,
                noStore: true);
        }

        var state = CreateUrlSafeToken(32);
        var nonce = CreateUrlSafeToken(32);
        var codeVerifier = CreateUrlSafeToken(48);
        var codeChallenge = ComputePkceS256Challenge(codeVerifier);

        var options = optionsMonitor.CurrentValue;
        var saved = await sessionStore.SaveOidcStateAsync(
            new BffOidcStateRecord(state, nonce, codeVerifier, returnTo, clock.GetUtcNow()),
            TimeSpan.FromSeconds(Math.Max(30, options.OidcStateTtlSeconds)),
            cancellationToken);
        if (saved.IsFailure)
        {
            return results.Failure(context, saved.Error!, BffChannel.Web, noStore: true);
        }

        var authorizeUri = oidcClient.BuildAuthorizationUrl(state, nonce, codeChallenge);
        context.Response.Headers.Location = authorizeUri.AbsoluteUri;
        return Results.StatusCode(StatusCodes.Status302Found);
    }

    private static async Task<IResult> CompleteWebLoginAsync(
        HttpContext context,
        IBffSessionStore sessionStore,
        IBffOidcClient oidcClient,
        IOptionsMonitor<BffApiOptions> optionsMonitor,
        BffHttpResults results,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        BffHttpResults.ApplyNoStore(context, noStore: true);

        var state = context.Request.Query["state"].ToString();
        var code = context.Request.Query["code"].ToString();
        var error = context.Request.Query["error"].ToString();

        if (string.IsNullOrWhiteSpace(state))
        {
            return results.Failure(context, BffErrors.InvalidOidcCallback(), BffChannel.Web, noStore: true);
        }

        var hasCode = !string.IsNullOrWhiteSpace(code);
        var hasError = !string.IsNullOrWhiteSpace(error);
        if (hasCode == hasError)
        {
            return results.Failure(context, BffErrors.InvalidOidcCallback(), BffChannel.Web, noStore: true);
        }

        var stateOutcome = await sessionStore.ConsumeOidcStateAsync(state, cancellationToken);
        if (stateOutcome.IsFailure)
        {
            return results.Failure(context, stateOutcome.Error!, BffChannel.Web, noStore: true);
        }

        var stateRecord = stateOutcome.Value;
        if (stateRecord is null)
        {
            return results.Failure(context, BffErrors.InvalidOidcCallback(), BffChannel.Web, noStore: true);
        }

        if (hasError)
        {
            return results.Failure(context, BffErrors.LoginCancelled(), BffChannel.Web, noStore: true);
        }

        var exchangeOutcome = await oidcClient.ExchangeAuthorizationCodeAsync(
            code,
            stateRecord.CodeVerifier,
            stateRecord.Nonce,
            cancellationToken);
        if (exchangeOutcome.IsFailure)
        {
            return results.Failure(context, exchangeOutcome.Error!, BffChannel.Web, noStore: true);
        }

        var options = optionsMonitor.CurrentValue;

        // Ротация идентификатора сессии при входе: удаляем возможную старую сессию.
        if (context.Request.Cookies.TryGetValue(options.SessionCookieName, out var previousSessionId)
            && !string.IsNullOrWhiteSpace(previousSessionId))
        {
            await sessionStore.DeleteSessionAsync(previousSessionId, cancellationToken);
        }

        var tokens = exchangeOutcome.Value!;
        var newSessionId = CreateUrlSafeToken(32);
        var csrfToken = CreateUrlSafeToken(32);
        var session = new BffSessionData(
            newSessionId,
            tokens.UserId,
            csrfToken,
            tokens.AccessToken,
            tokens.ExpiresAtUtc,
            tokens.RefreshToken,
            tokens.IdToken,
            clock.GetUtcNow());

        var saveSessionOutcome = await sessionStore.SaveSessionAsync(
            session,
            TimeSpan.FromMinutes(Math.Max(5, options.SessionTtlMinutes)),
            cancellationToken);
        if (saveSessionOutcome.IsFailure)
        {
            return results.Failure(context, saveSessionOutcome.Error!, BffChannel.Web, noStore: true);
        }

        AppendSessionCookie(context.Response, options.SessionCookieName, newSessionId);
        var destination = IsSafeRelativeReturnTo(stateRecord.ReturnTo) ? stateRecord.ReturnTo : "/";
        context.Response.Headers.Location = destination;
        return Results.StatusCode(StatusCodes.Status302Found);
    }

    private static async Task<IResult> GetWebSessionAsync(
        HttpContext context,
        BffChannelAuthenticator authenticator,
        BffHttpResults results,
        CancellationToken cancellationToken)
    {
        var sessionOutcome = await authenticator.TryResolveWebSessionAsync(context, cancellationToken);
        if (sessionOutcome.IsFailure)
        {
            return results.Failure(context, sessionOutcome.Error!, BffChannel.Web, noStore: true);
        }

        var session = sessionOutcome.Value;
        var dto = session is null
            ? new WebSessionDto(Authenticated: false, CsrfToken: null)
            : new WebSessionDto(Authenticated: true, CsrfToken: session.CsrfToken);
        return results.Ok(context, dto, noStore: true);
    }

    private static async Task<IResult> EndWebSessionAsync(
        HttpContext context,
        BffChannelAuthenticator authenticator,
        IBffSessionStore sessionStore,
        IBffOidcClient oidcClient,
        IOptionsMonitor<BffApiOptions> optionsMonitor,
        BffHttpResults results,
        CancellationToken cancellationToken)
    {
        var auth = await authenticator.AuthenticateAsync(context, BffChannel.Web, requireCsrf: true, cancellationToken);
        if (auth.IsFailure)
        {
            return results.Failure(context, auth.Error!, BffChannel.Web, noStore: true);
        }

        var session = auth.Value!.WebSession!;
        var deleteOutcome = await sessionStore.DeleteSessionAsync(session.SessionId, cancellationToken);
        if (deleteOutcome.IsFailure)
        {
            return results.Failure(context, deleteOutcome.Error!, BffChannel.Web, noStore: true);
        }

        await oidcClient.RevokeSessionAsync(session.RefreshToken, session.IdToken, cancellationToken);
        ClearSessionCookie(context.Response, optionsMonitor.CurrentValue.SessionCookieName);
        return results.NoContentNoStore(context);
    }

    internal static bool IsSafeRelativeReturnTo(string? returnTo)
    {
        if (string.IsNullOrEmpty(returnTo) || returnTo.Length > 1024)
        {
            return false;
        }

        if (!returnTo.StartsWith('/'))
        {
            return false;
        }

        if (returnTo.StartsWith("//", StringComparison.Ordinal)
            || returnTo.Contains('\\', StringComparison.Ordinal)
            || returnTo.Any(char.IsControl))
        {
            return false;
        }

        return true;
    }

    internal static string ComputePkceS256Challenge(string codeVerifier)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier));
        return Base64UrlEncode(hash);
    }

    private static string CreateUrlSafeToken(int byteCount) =>
        Base64UrlEncode(RandomNumberGenerator.GetBytes(byteCount));

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static void AppendSessionCookie(HttpResponse response, string cookieName, string sessionId) =>
        response.Headers.Append(
            "Set-Cookie",
            $"{cookieName}={sessionId}; Path=/; Secure; HttpOnly; SameSite=Lax");

    private static void ClearSessionCookie(HttpResponse response, string cookieName) =>
        response.Headers.Append(
            "Set-Cookie",
            $"{cookieName}=; Path=/; Secure; HttpOnly; SameSite=Lax; Max-Age=0");
}
