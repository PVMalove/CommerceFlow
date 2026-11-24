using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Application.Products.Queries;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.GetProductAudit;

/// <summary>
/// Параметры маршрута журнала аудита товара (<c>GET /api/v1/products/{productId}/audit</c>) с O(1) привязкой <see cref="AuthenticatedActor"/>.
/// </summary>
internal readonly record struct GetProductAuditRequest(
    [property: FromRoute(Name = "productId")] Guid ProductId,
    AuthenticatedActor Actor)
{
    public GetProductAuditQuery ToQuery() => new(ProductId, Actor);
}
