using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Security.Identity.Abstractions;

namespace ProductsFlow.Catalog.Api.Authentication;

/// <summary>
/// Создаёт principal только из проверенного JWT subject; роль не берётся из claims токена.
/// </summary>
/// <param name="options">Параметры схемы аутентификации.</param>
/// <param name="logger">Фабрика журналов аутентификации.</param>
/// <param name="encoder">Кодировщик значений протокола.</param>
/// <param name="verifier">Проверка JWT по публичным ключам Identity.</param>
/// <param name="results">Безопасные HTTP-конверты отказов.</param>
public sealed class CatalogBearerHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IAccessTokenVerifier verifier,
    CatalogHttpResults results) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    /// <inheritdoc />
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.ContainsKey("Authorization"))
        {
            return AuthenticateResult.NoResult();
        }

        var authorization = Request.Headers.Authorization;
        if (authorization.Count != 1 || authorization[0] is not { } header
                                     || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.Fail("Invalid bearer token.");
        }

        var token = header[7..];
        var verified = await verifier.VerifyAsync(token, Context.RequestAborted);
        if (verified.IsFailure)
        {
            return AuthenticateResult.Fail("Invalid bearer token.");
        }

        // Сохраняем уже разобранный CatalogActor в HttpContext.Features один раз на запрос:
        // HTTP BindAsync (AuthenticatedActor/OptionalActor) и gRPC получают его за O(1) без повторного Guid.Parse и Claims-поиска.
        Context.Features.Set<ICatalogActorFeature>(new CatalogActorFeature(new CatalogActor(verified.Value, token)));

        var identity = new ClaimsIdentity([new Claim("sub", verified.Value.ToString())], Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    /// <inheritdoc />
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer";
        return results.Failure(401, "UNAUTHORIZED", Request.Headers.ContainsKey("Authorization")
            ? "Не удалось проверить токен"
            : "Требуется авторизация").ExecuteAsync(Context);
    }

    /// <inheritdoc />
    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        results.Failure(403, "FORBIDDEN", "Доступ запрещён").ExecuteAsync(Context);
}
