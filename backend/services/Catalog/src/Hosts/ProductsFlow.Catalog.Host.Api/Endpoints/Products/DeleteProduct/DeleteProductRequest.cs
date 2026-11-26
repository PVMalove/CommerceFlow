using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Application.Products.Commands;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.DeleteProduct;

/// <summary>
/// Параметры маршрута удаления товара (<c>DELETE /api/v1/products/{productId}</c>) с O(1) привязкой <see cref="AuthenticatedActor"/>.
/// </summary>
internal readonly record struct DeleteProductRequest(
    [property: FromRoute(Name = "productId")]
    Guid ProductId,
    AuthenticatedActor Actor)
{
    public DeleteProductCommand ToCommand() => new(ProductId, Actor);
}
