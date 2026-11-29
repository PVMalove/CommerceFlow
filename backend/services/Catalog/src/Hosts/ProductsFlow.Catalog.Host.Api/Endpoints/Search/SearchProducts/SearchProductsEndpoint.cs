using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Search.Queries;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Kernel.Platform.Pagination;
using ProductsFlow.Observability.Hardening;

namespace ProductsFlow.Catalog.Api.Endpoints.Search.SearchProducts;

/// <summary>
/// Публичный полнотекстовый поиск товаров (<c>GET /api/v1/products/search</c>) через OpenSearch и Redis-декоратор.
/// </summary>
internal sealed class SearchProductsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/products/search", static async (
                [AsParameters] SearchProductsRequest request,
                HttpContext httpContext,
                [FromServices] IQueryHandler<SearchProductsQuery, Page<ProductView>> handler,
                [FromServices] CatalogHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(request.ToQuery(), cancellationToken);
                if (result.IsSuccess)
                {
                    var notModified = HttpCacheHeaders.TryApplyPublicCache(
                        httpContext,
                        HttpCacheHeaders.ComputeWeakETag(result.Value),
                        maxAgeSeconds: 15,
                        staleWhileRevalidateSeconds: 30);
                    if (notModified is not null)
                    {
                        return notModified;
                    }
                }

                return result.MatchSearchPage(results);
            })
            .RequireRateLimiting(ProductsFlowRateLimitPolicies.Search)
            .WithName("SearchProducts")
            .WithSummary("Полнотекстовый поиск активных товаров через OpenSearch и Redis")
            .WithTags(EndpointTags.ProductSearch)
            .Produces<ApiResponse<IReadOnlyList<ProductView>>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity);
    }
}
