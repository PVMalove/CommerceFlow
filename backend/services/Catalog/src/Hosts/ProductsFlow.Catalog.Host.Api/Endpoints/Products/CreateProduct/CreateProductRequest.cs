using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Products.Commands;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.CreateProduct;

/// <summary>
/// Request создания товара (<c>POST /api/v1/products</c>); владелец определяется исключительно проверенным токеном.
/// </summary>
internal sealed record CreateProductRequest(
    string? Name = null,
    string? Category = null,
    decimal? Price = null,
    string? Description = "")
{
    public CreateProductCommand ToCommand(CatalogActor actor) =>
        new(actor, Name ?? string.Empty, Description!, Price ?? -1m, Category ?? string.Empty);
}
