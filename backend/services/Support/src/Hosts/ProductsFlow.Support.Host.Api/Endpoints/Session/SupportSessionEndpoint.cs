using ProductsFlow.Support.Api.Authentication;
using ProductsFlow.Support.Host.Api.Authentication;

namespace ProductsFlow.Support.Host.Api.Endpoints.Session;

/// <summary>
/// REPR-эндпоинты управления HttpOnly cookie-сессией Support (<c>POST/DELETE/GET /api/v1/support/session</c>).
/// </summary>
public sealed class SupportSessionEndpoint : IEndpoint
{
    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/support").AddEndpointFilter<SupportAccessFilter>();

        group.MapPost("/session", (HttpContext context, IConfiguration configuration) =>
        {
            var token = SupportCredentials.ReadBearer(context.Request);
            if (token is null || token.Length > 3800)
            {
                return Results.BadRequest(new { code = "invalid_session_token" });
            }

            context.Response.Cookies.Append(SupportCredentials.CookieName, token, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Secure = configuration["Support:PublicOrigin"]?.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                         ?? true,
                Path = "/api/v1/support"
            });
            return Results.NoContent();
        });

        group.MapDelete("/session", (HttpContext context) =>
        {
            context.Response.Cookies.Delete(SupportCredentials.CookieName,
                new CookieOptions { Path = "/api/v1/support" });
            return Results.NoContent();
        });

        group.MapGet("/session", (HttpContext context) => Results.Ok(AuthenticatedSupportActor.From(context).Value));
    }
}
