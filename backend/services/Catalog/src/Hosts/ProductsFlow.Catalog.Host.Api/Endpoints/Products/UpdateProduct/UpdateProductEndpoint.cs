using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Products.Commands;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.UpdateProduct;

/// <summary>
/// Частичное обновление карточки товара (<c>PATCH /api/v1/products/{productId}</c>).
/// </summary>
internal sealed class UpdateProductEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPatch("/api/v1/products/{productId}", static async (
                Guid productId,
                UpdateProductRequest request,
                AuthenticatedActor actor,
                [FromServices] ICommandHandler<UpdateProductCommand, ProductView> handler,
                [FromServices] CatalogHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(request.ToCommand(productId, actor), cancellationToken);
                return result.MatchOk(results);
            })
            .RequireAuthorization()
            .WithName("UpdateProduct")
            .WithSummary("Частично обновляет свойства существующего товара")
            .WithTags(EndpointTags.Products)
            .Produces<ApiResponse<ProductView>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity);
    }
}
