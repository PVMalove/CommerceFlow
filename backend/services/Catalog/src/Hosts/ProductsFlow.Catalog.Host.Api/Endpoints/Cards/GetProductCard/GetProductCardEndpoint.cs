using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application.ReadModels;
using ProductsFlow.Catalog.Application.ReadModels.Queries;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Observability.Hardening;

namespace ProductsFlow.Catalog.Api.Endpoints.Cards.GetProductCard;

/// <summary>
/// Получение одной кросс-сервисной карточки товара (<c>GET /api/v1/catalog/cards/{productId}</c>) из Read-Model БД.
/// </summary>
internal sealed class GetProductCardEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/catalog/cards/{productId:guid}", static async (
                [AsParameters] GetProductCardRequest request,
                HttpContext httpContext,
                [FromServices] IQueryHandler<GetProductCardQuery, CatalogProductCardView> handler,
                [FromServices] CatalogHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(request.ToQuery(), cancellationToken);
                if (result.IsSuccess)
                {
                    var notModified = HttpCacheHeaders.TryApplyPublicCache(
                        httpContext,
                        HttpCacheHeaders.ComputeWeakETag(result.Value),
                        maxAgeSeconds: 30,
                        staleWhileRevalidateSeconds: 60,
                        varyByAuthorization: true);
                    if (notModified is not null)
                    {
                        return notModified;
                    }
                }

                return result.MatchOk(results);
            })
            .AddEndpointFilter<OptionalCatalogAuthenticationFilter>()
            .WithName("GetProductCard")
            .WithSummary("Возвращает кросс-сервисную карточку товара (Catalog + Identity + Inventory + Order)")
            .WithTags(EndpointTags.CatalogCards)
            .Produces<ApiResponse<CatalogProductCardView>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound);
    }
}
