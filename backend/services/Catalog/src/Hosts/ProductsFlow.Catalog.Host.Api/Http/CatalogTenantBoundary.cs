using Microsoft.AspNetCore.Authentication;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Domain.UnitOfWork;

namespace ProductsFlow.Catalog.Api.Http;

internal static class CatalogTenantBoundary
{
    internal const string Header = "X-Catalog-Tenant";

    internal static async Task<int> BindAsync(
        HttpContext context, ICatalogTenantStore store, CatalogRequestTenant tenant)
    {
        var headers = context.Request.Headers[Header];
        if (headers.Count != 1 || !Guid.TryParseExact(headers[0], "D", out var tenantId) || tenantId == Guid.Empty)
        {
            return StatusCodes.Status400BadRequest;
        }

        var actor = context.Features.Get<ICatalogActorFeature>()?.Actor;
        if (actor is null && context.Request.Headers.ContainsKey("Authorization"))
        {
            return StatusCodes.Status401Unauthorized;
        }

        if (actor is not null && !await store.IsMemberAsync(tenantId, actor.Id, context.RequestAborted))
        {
            return StatusCodes.Status403Forbidden;
        }

        tenant.Id = tenantId;
        return StatusCodes.Status200OK;
    }
}

internal sealed class CatalogTenantMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, ICatalogTenantStore store, CatalogRequestTenant tenant)
    {
        if (context.GetEndpoint() is not null && context.Request.Path.StartsWithSegments("/api/v1"))
        {
            var status = await CatalogTenantBoundary.BindAsync(context, store, tenant);
            if (status != StatusCodes.Status200OK)
            {
                if (status == StatusCodes.Status401Unauthorized)
                {
                    await context.ChallengeAsync();
                    return;
                }

                context.Response.StatusCode = status;
                return;
            }
        }

        await next(context);
    }
}

internal sealed class RequestCatalogUnitOfWorkFactory(CatalogRequestTenant tenant, ICatalogTenantStore store)
    : ICatalogUnitOfWorkFactory
{
    public Task<ICatalogUnitOfWork> BeginAsync(
        Guid? actorUserId = null, string? traceContext = null, CancellationToken cancellationToken = default) =>
        store.BeginTenantAsync(tenant.Id, actorUserId, traceContext, cancellationToken);
}
