using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application.Products.Queries;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.GetProductAudit;

/// <summary>
/// История аудита изменений товара (<c>GET /api/v1/products/{productId}/audit</c>, только для администраторов).
/// </summary>
internal sealed class GetProductAuditEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/products/{productId}/audit", static async (
                [AsParameters] GetProductAuditRequest request,
                [FromServices] IQueryHandler<GetProductAuditQuery, IReadOnlyList<ProductAuditEntry>> handler,
                [FromServices] CatalogHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(request.ToQuery(), cancellationToken);
                return result.MatchOk(results);
            })
            .RequireAuthorization()
            .WithName("GetProductAudit")
            .WithSummary("Возвращает журнал аудита событий товара для администратора")
            .WithTags(EndpointTags.Products)
            .Produces<ApiResponse<IReadOnlyList<ProductAuditEntry>>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound);
    }
}
