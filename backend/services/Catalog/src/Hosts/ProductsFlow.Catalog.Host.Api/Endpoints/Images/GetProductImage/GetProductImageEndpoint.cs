using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application.Images;
using ProductsFlow.Catalog.Application.Images.Queries;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Catalog.Api.Endpoints.Images.GetProductImage;

/// <summary>
/// Получение presigned URL изображения товара (<c>GET /api/v1/products/{productId}/image</c>).
/// </summary>
internal sealed class GetProductImageEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/products/{productId:guid}/image", static async (
                [AsParameters] GetProductImageRequest request,
                [FromServices] IQueryHandler<GetProductImageQuery, ProductImageView> handler,
                [FromServices] CatalogHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(request.ToQuery(), cancellationToken);
                return result.MatchOk(results);
            })
            .AddEndpointFilter<OptionalCatalogAuthenticationFilter>()
            .WithName("GetProductImage")
            .WithSummary("Возвращает подписанную ссылку на изображение товара")
            .WithTags(EndpointTags.ProductImages)
            .Produces<ApiResponse<ProductImageView>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound);
    }
}
