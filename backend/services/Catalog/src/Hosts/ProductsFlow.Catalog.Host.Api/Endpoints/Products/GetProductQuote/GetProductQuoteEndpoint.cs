using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Filters;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Products.Queries;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.GetProductQuote;

/// <summary>
/// HTTP-котировка товара для оформления заказа (<c>GET /api/v1/products/{productId}/quote</c>).
/// </summary>
internal sealed class GetProductQuoteEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/products/{productId}/quote", static async (
                [AsParameters] GetProductQuoteRequest request,
                [FromServices] IQueryHandler<GetCheckoutQuoteQuery, CheckoutQuoteView> handler,
                [FromServices] CatalogHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(request.ToQuery(), cancellationToken);
                return result.MatchOk(results);
            })
            .RequireAuthorization()
            .WithRequestValidation<GetProductQuoteRequest>()
            .WithName("GetProductQuote")
            .WithSummary("Рассчитывает котировку товара в копейках для оформления заказа")
            .WithTags(EndpointTags.Products)
            .Produces<ApiResponse<CheckoutQuoteView>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity);
    }
}
