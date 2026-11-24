using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Products.Commands;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.UpdateProduct;

/// <summary>
/// Request частичного обновления товара (<c>PATCH /api/v1/products/{productId}</c>); <c>null</c> сохраняет прежнее значение поля.
/// </summary>
internal sealed record UpdateProductRequest(
    string? Name = null,
    string? Description = null,
    decimal? Price = null,
    string? Category = null)
{
    public UpdateProductCommand ToCommand(Guid productId, CatalogActor actor) =>
        new(productId, actor, Name, Description, Price, Category);
}
