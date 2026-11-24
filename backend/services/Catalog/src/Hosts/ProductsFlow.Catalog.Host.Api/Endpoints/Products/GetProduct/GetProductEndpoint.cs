using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Products.Queries;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.GetProduct;

/// <summary>
/// Получение карточки товара (<c>GET /api/v1/products/{productId}</c>) с опциональной аутентификацией владельца/администратора.
/// </summary>
internal sealed class GetProductEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/products/{productId}", static async (
                [AsParameters] GetProductRequest request,
                [FromServices] IQueryHandler<GetProductQuery, ProductView> handler,
                [FromServices] CatalogHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(request.ToQuery(), cancellationToken);
                return result.MatchOk(results);
            })
            .AddEndpointFilter<OptionalCatalogAuthenticationFilter>()
            .WithName("GetProduct")
            .WithSummary("Возвращает карточку товара с проверкой правил видимости")
            .WithTags(EndpointTags.Products)
            .Produces<ApiResponse<ProductView>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity);
    }
}
