using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Host.Api.Http;
using ProductsFlow.Security.Identity.Abstractions;

namespace ProductsFlow.Order.Host.Api.Authentication;

/// <summary>
/// Создаёт principal только из проверенного JWT subject; роль не доверяется произвольным claims токена.
/// </summary>
/// <param name="options">Параметры схемы аутентификации.</param>
/// <param name="logger">Фабрика журналов аутентификации.</param>
/// <param name="encoder">Кодировщик значений протокола.</param>
/// <param name="verifier">Проверка JWT по публичным ключам Identity.</param>
/// <param name="results">Безопасные HTTP-конверты отказов.</param>
public sealed class OrderBearerHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IAccessTokenVerifier verifier,
    OrderHttpResults results) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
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
        var verified = await verifier.VerifyAsync(token, Context.RequestAborted);
        if (verified.IsFailure)
        {
            return AuthenticateResult.Fail("Invalid bearer token.");
        }

        Context.Features.Set<IOrderActorFeature>(
            new OrderActorFeature(new Actor(verified.Value, ActorRole.User), token));

        var identity = new ClaimsIdentity([new Claim("sub", verified.Value.ToString())], Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    /// <inheritdoc />
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        if (Request.ContentType is not null
            && Request.ContentType.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase))
        {
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }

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
    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        if (Request.ContentType is not null
            && Request.ContentType.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase))
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }

        return results.Failure(StatusCodes.Status403Forbidden, "FORBIDDEN", "Доступ запрещён").ExecuteAsync(Context);
    }
}
