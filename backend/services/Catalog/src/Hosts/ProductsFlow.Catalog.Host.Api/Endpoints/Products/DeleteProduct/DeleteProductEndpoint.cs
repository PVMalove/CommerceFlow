using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application.Products.Commands;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.DeleteProduct;

/// <summary>
/// Удаление товара (<c>DELETE /api/v1/products/{productId}</c>).
/// </summary>
internal sealed class DeleteProductEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapDelete("/api/v1/products/{productId}", static async (
                [AsParameters] DeleteProductRequest request,
                [FromServices] ICommandHandler<DeleteProductCommand> handler,
                [FromServices] CatalogHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(request.ToCommand(), cancellationToken);
                return result.MatchUnit(results);
            })
            .RequireAuthorization()
            .WithName("DeleteProduct")
            .WithSummary("Удаляет товар (tombstone в Event Store)")
            .WithTags(EndpointTags.Products)
            .Produces<ApiResponse<object?>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound);
    }
}
