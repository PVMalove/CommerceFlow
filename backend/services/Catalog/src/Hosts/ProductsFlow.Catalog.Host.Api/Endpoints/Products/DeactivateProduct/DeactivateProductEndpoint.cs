using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Products.Commands;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.DeactivateProduct;

/// <summary>
/// Деактивация товара (<c>PATCH /api/v1/products/{productId}/deactivate</c>).
/// </summary>
internal sealed class DeactivateProductEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPatch("/api/v1/products/{productId}/deactivate", static async (
                [AsParameters] DeactivateProductRequest request,
                [FromServices] ICommandHandler<DeactivateProductCommand, ProductView> handler,
                [FromServices] CatalogHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(request.ToCommand(), cancellationToken);
                return result.MatchOk(results);
            })
            .RequireAuthorization()
            .WithName("DeactivateProduct")
            .WithSummary("Скрывает товар с публичной витрины")
            .WithTags(EndpointTags.Products)
            .Produces<ApiResponse<ProductView>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound);
    }
}
