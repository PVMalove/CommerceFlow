using ProductsFlow.Support.Application.Identity;
using ProductsFlow.Support.Application.Tickets;
using System.Text.Json;

namespace ProductsFlow.Support.Api.Authentication;

internal sealed class SupportAccessFilter : IEndpointFilter
{
    public SupportAccessFilter()
    {
    }

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        var request = context.Request;
        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method) &&
            (request.Cookies.ContainsKey(SupportCredentials.CookieName) || request.Path == "/api/v1/support/session") &&
            !IsSameOrigin(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        try
        {
            var identity = context.RequestServices.GetRequiredService<ISupportIdentity>();
            var actor = await identity.ResolveAsync(SupportCredentials.ReadToken(request), context.RequestAborted);
            if (actor is null)
            {
                return Results.Unauthorized();
            }

            context.Items[typeof(SupportActor)] = actor;
        }
        catch (Exception exception) when (!context.RequestAborted.IsCancellationRequested &&
                                          exception is HttpRequestException or IOException or JsonException
                                              or OperationCanceledException)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        return await next(invocation);
    }

    public static SupportActor Current(HttpContext context)
    {
        return (SupportActor)context.Items[typeof(SupportActor)]!;
    }

    public static bool IsSameOrigin(HttpContext context)
    {
        var origin = context.Request.Headers.Origin;
        var configuredOrigin = context.RequestServices.GetRequiredService<IConfiguration>()["Support:PublicOrigin"];
        return origin.Count == 1 && configuredOrigin is not null &&
               string.Equals(configuredOrigin.TrimEnd('/'), origin[0], StringComparison.OrdinalIgnoreCase);
    }
}
