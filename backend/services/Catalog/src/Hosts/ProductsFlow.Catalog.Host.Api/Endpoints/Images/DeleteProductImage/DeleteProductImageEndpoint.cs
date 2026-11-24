using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application.Images.Commands;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Catalog.Api.Endpoints.Images.DeleteProductImage;

/// <summary>
/// Удаление изображения товара (<c>DELETE /api/v1/products/{productId}/image</c>).
/// </summary>
internal sealed class DeleteProductImageEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapDelete("/api/v1/products/{productId:guid}/image", static async (
                [AsParameters] DeleteProductImageRequest request,
                [FromServices] ICommandHandler<DeleteProductImageCommand> handler,
                [FromServices] CatalogHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(request.ToCommand(), cancellationToken);
                return result.MatchUnit(results);
            })
            .RequireAuthorization()
            .WithName("DeleteProductImage")
            .WithSummary("Удаляет изображение товара из MinIO и метаданных")
            .WithTags(EndpointTags.ProductImages)
            .Produces<ApiResponse<object?>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound);
    }
}
