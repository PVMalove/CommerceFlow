using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Application.Products.Queries;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.GetProductQuote;

/// <summary>
/// Параметры запроса котировки (<c>GET /api/v1/products/{productId}/quote?quantity=...</c>) с O(1) привязкой <see cref="AuthenticatedActor"/>.
/// </summary>
internal readonly record struct GetProductQuoteRequest(
    [property: FromRoute(Name = "productId")]
    Guid ProductId,
    [property: FromQuery(Name = "quantity")]
    string? Quantity,
    AuthenticatedActor Actor)
{
    public GetCheckoutQuoteQuery ToQuery() =>
        new(ProductId, int.Parse(Quantity!, NumberStyles.Integer, CultureInfo.InvariantCulture), Actor);
}
