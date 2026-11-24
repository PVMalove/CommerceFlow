using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Filters;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Search.Queries;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Kernel.Platform.Pagination;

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
                [FromServices] IQueryHandler<SearchProductsQuery, Page<ProductView>> handler,
                [FromServices] CatalogHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(request.ToQuery(), cancellationToken);
                return result.MatchSearchPage(results);
            })
            .WithRequestValidation<SearchProductsRequest>()
            .WithName("SearchProducts")
            .WithSummary("Полнотекстовый поиск активных товаров через OpenSearch и Redis")
            .WithTags(EndpointTags.ProductSearch)
            .Produces<ApiResponse<IReadOnlyList<ProductView>>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity);
    }
}
