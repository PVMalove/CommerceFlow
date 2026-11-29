using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Products.Queries;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Kernel.Platform.Pagination;
using ProductsFlow.Observability.Hardening;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.ListProducts;

/// <summary>
/// Публичный курсорный список товаров (<c>GET /api/v1/products</c>) с двунаправленной keyset-пагинацией.
/// </summary>
internal sealed class ListProductsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/products", static async (
                [AsParameters] ListProductsRequest request,
                HttpContext httpContext,
                [FromServices] IQueryHandler<ListProductsQuery, Page<ProductView>> handler,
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

                return result.MatchBidirectionalPage(results);
            })
            .WithName("ListProducts")
            .WithSummary("Возвращает страницу активных товаров с двунаправленными keyset-курсорами")
            .WithTags(EndpointTags.Products)
            .Produces<ApiResponse<IReadOnlyList<ProductView>>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity);
    }
}
