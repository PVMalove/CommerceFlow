using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using ProductsFlow.Inventory.Host.Api.Http;

namespace ProductsFlow.Inventory.Host.Api.Authentication;

/// <summary>
/// Схема Bearer-аутентификации Inventory API: делегирует проверку <see cref="IInventoryActorResolver"/>
/// и однократно сохраняет результат в <see cref="IInventoryActorFeature"/>.
/// </summary>
/// <param name="options">Параметры схемы аутентификации.</param>
/// <param name="logger">Фабрика журналов.</param>
/// <param name="encoder">Кодировщик протокола.</param>
/// <param name="actorResolver">Доверенный резолвер инициатора и роли.</param>
/// <param name="results">Фабрика безопасных HTTP-конвертов.</param>
public sealed class InventoryBearerHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IInventoryActorResolver actorResolver,
    InventoryHttpResults results) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    /// <inheritdoc />
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.ContainsKey("Authorization"))
        {
            return AuthenticateResult.NoResult();
        }

        var authorization = Request.Headers.Authorization;
        if (authorization.Count != 1
            || authorization[0] is not { } header
            || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.Fail("Invalid bearer token.");
        }

        var token = header[7..];
        var resolved = await actorResolver.ResolveAsync(token, Context.RequestAborted);
        if (resolved.IsFailure)
        {
            return AuthenticateResult.Fail("Invalid bearer token.");
        }

        Context.Features.Set<IInventoryActorFeature>(new InventoryActorFeature(resolved.Value, token));

        var identity = new ClaimsIdentity([new Claim("sub", resolved.Value.Id.ToString("D"))], Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    /// <inheritdoc />
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer";
        return results.Failure(
                StatusCodes.Status401Unauthorized,
                "UNAUTHORIZED",
                Request.Headers.ContainsKey("Authorization")
                    ? "Не удалось проверить токен"
                    : "Требуется авторизация")
            .ExecuteAsync(Context);
    }

    /// <inheritdoc />
    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        results.Failure(StatusCodes.Status403Forbidden, "FORBIDDEN", "Доступ запрещён").ExecuteAsync(Context);
}
