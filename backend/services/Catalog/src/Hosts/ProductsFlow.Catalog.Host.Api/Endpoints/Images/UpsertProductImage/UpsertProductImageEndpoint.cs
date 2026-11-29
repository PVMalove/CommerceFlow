using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application.Images;
using ProductsFlow.Catalog.Application.Images.Commands;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Observability.Hardening;

namespace ProductsFlow.Catalog.Api.Endpoints.Images.UpsertProductImage;

/// <summary>
/// Zero-Disk / Zero-LOH загрузка или замена изображения товара (<c>PUT /api/v1/products/{productId}/image</c>).
/// </summary>
internal sealed class UpsertProductImageEndpoint : IEndpoint
{
    private const long MaxUploadEnvelopeBytes = ImageSizeBytes.MaxBytes + (64 * 1024);

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("/api/v1/products/{productId:guid}/image", static async (
                [AsParameters] UpsertProductImageRequest request,
                HttpRequest httpRequest,
                [FromServices] ImageUploadReader uploadReader,
                [FromServices] ICommandHandler<UpsertProductImageCommand, ProductImageMutationView> handler,
                [FromServices] CatalogHttpResults results,
                CancellationToken cancellationToken) =>
            {
                await using var upload = await uploadReader.ReadAsync(httpRequest, cancellationToken);
                if (upload.ErrorResult is not null)
                {
                    return upload.ErrorResult;
                }

                var result = await handler.Handle(request.ToCommand(upload), cancellationToken);
                return result.MatchImageMutation(results);
            })
            .RequireAuthorization()
            .RequireRateLimiting(ProductsFlowRateLimitPolicies.Upload)
            .WithMetadata(new RequestSizeLimitAttribute(MaxUploadEnvelopeBytes))
            .WithName("UpsertProductImage")
            .WithSummary("Загружает или заменяет изображение товара без временных файлов и LOH")
            .WithTags(EndpointTags.ProductImages)
            .Produces<ApiResponse<ProductImageMutationView>>(StatusCodes.Status201Created)
            .Produces<ApiResponse<ProductImageMutationView>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status413PayloadTooLarge)
            .Produces<ErrorResponse>(StatusCodes.Status415UnsupportedMediaType)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity);
    }
}
