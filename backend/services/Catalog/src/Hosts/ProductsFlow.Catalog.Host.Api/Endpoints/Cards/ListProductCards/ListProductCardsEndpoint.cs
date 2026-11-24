using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Filters;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application.ReadModels;
using ProductsFlow.Catalog.Application.ReadModels.Queries;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Api.Endpoints.Cards.ListProductCards;

/// <summary>
/// Сборная витрина карточек товаров (<c>GET /api/v1/catalog/cards</c>) из выделенной PostgreSQL Read-Model БД (Dapper).
/// </summary>
internal sealed class ListProductCardsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/catalog/cards", static async (
                [AsParameters] ListProductCardsRequest request,
                [FromServices] IQueryHandler<ListProductCardsQuery, Page<CatalogProductCardView>> handler,
                [FromServices] CatalogHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(request.ToQuery(), cancellationToken);
                return result.MatchCardsPage(results);
            })
            .WithRequestValidation<ListProductCardsRequest>()
            .WithName("ListProductCards")
            .WithSummary("Курсорный список кросс-сервисных карточек товаров из PostgreSQL Read-Model БД")
            .WithTags(EndpointTags.CatalogCards)
            .Produces<ApiResponse<IReadOnlyList<CatalogProductCardView>>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity);
    }
}
