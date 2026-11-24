using Microsoft.AspNetCore.Authentication;

namespace ProductsFlow.Catalog.Api.Authentication;

/// <summary>
/// Сохраняет анонимное чтение, но не допускает откат к анонимности при предъявленном невалидном токене.
/// </summary>
public sealed class OptionalCatalogAuthenticationFilter : IEndpointFilter
{
    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (context.HttpContext.Request.Headers.ContainsKey("Authorization")
            && !(await context.HttpContext.AuthenticateAsync("Bearer")).Succeeded)
        {
            return Results.Challenge(authenticationSchemes: ["Bearer"]);
        }

        return await next(context);
    }
}
