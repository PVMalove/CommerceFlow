using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Application.Products.Commands;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.DeactivateProduct;

/// <summary>
/// Параметры маршрута деактивации товара (<c>PATCH /api/v1/products/{productId}/deactivate</c>) с O(1) привязкой <see cref="AuthenticatedActor"/>.
/// </summary>
internal readonly record struct DeactivateProductRequest(
    [property: FromRoute(Name = "productId")]
    Guid ProductId,
    AuthenticatedActor Actor)
{
    public DeactivateProductCommand ToCommand() => new(ProductId, Actor);
}
