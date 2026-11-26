using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Application.Products.Queries;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.GetProduct;

/// <summary>
/// Параметры маршрута получения карточки товара (<c>GET /api/v1/products/{productId}</c>) с O(1) привязкой <see cref="OptionalActor"/>.
/// </summary>
internal readonly record struct GetProductRequest(
    [property: FromRoute(Name = "productId")]
    Guid ProductId,
    OptionalActor Actor)
{
    public GetProductQuery ToQuery() => new(ProductId, Actor);
}
