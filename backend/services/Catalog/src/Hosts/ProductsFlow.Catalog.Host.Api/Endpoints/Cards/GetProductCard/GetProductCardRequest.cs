using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Application.ReadModels.Queries;

namespace ProductsFlow.Catalog.Api.Endpoints.Cards.GetProductCard;

/// <summary>
/// Параметры маршрута получения одной карточки витрины (<c>GET /api/v1/catalog/cards/{productId}</c>) с O(1) привязкой <see cref="OptionalActor"/>.
/// </summary>
internal readonly record struct GetProductCardRequest(
    [property: FromRoute(Name = "productId")]
    Guid ProductId,
    OptionalActor Actor)
{
    public GetProductCardQuery ToQuery() => new(ProductId, Actor);
}
