using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Application.Products.Commands;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.ActivateProduct;

/// <summary>
/// Параметры маршрута активации товара (<c>PATCH /api/v1/products/{productId}/activate</c>) с O(1) привязкой <see cref="AuthenticatedActor"/>.
/// </summary>
internal readonly record struct ActivateProductRequest(
    [property: FromRoute(Name = "productId")]
    Guid ProductId,
    AuthenticatedActor Actor)
{
    public ActivateProductCommand ToCommand() => new(ProductId, Actor);
}
