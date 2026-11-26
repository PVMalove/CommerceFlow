using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Application.Images.Commands;

namespace ProductsFlow.Catalog.Api.Endpoints.Images.DeleteProductImage;

/// <summary>
/// Параметры маршрута удаления изображения товара (<c>DELETE /api/v1/products/{productId}/image</c>) с O(1) привязкой <see cref="AuthenticatedActor"/>.
/// </summary>
internal readonly record struct DeleteProductImageRequest(
    [property: FromRoute(Name = "productId")]
    Guid ProductId,
    AuthenticatedActor Actor)
{
    public DeleteProductImageCommand ToCommand() => new(ProductId, Actor);
}
