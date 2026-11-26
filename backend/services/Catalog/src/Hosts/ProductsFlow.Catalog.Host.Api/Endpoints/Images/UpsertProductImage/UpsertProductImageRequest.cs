using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application.Images.Commands;

namespace ProductsFlow.Catalog.Api.Endpoints.Images.UpsertProductImage;

/// <summary>
/// Параметры маршрута загрузки/замены изображения (<c>PUT /api/v1/products/{productId}/image</c>) с O(1) привязкой <see cref="AuthenticatedActor"/>.
/// </summary>
internal readonly record struct UpsertProductImageRequest(
    [property: FromRoute(Name = "productId")]
    Guid ProductId,
    AuthenticatedActor Actor)
{
    public UpsertProductImageCommand ToCommand(ImageUploadPayload upload) =>
        upload.ToCommand(ProductId, Actor);
}
