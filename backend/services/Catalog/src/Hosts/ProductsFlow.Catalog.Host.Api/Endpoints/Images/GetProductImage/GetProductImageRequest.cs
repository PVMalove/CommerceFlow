using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Application.Images.Queries;

namespace ProductsFlow.Catalog.Api.Endpoints.Images.GetProductImage;

/// <summary>
/// Параметры маршрута получения ссылки на изображение (<c>GET /api/v1/products/{productId}/image</c>) с O(1) привязкой <see cref="OptionalActor"/>.
/// </summary>
internal readonly record struct GetProductImageRequest(
    [property: FromRoute(Name = "productId")]
    Guid ProductId,
    OptionalActor Actor)
{
    public GetProductImageQuery ToQuery() => new(ProductId, Actor);
}
