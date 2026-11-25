using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Order.Application.Cart.Queries;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Host.Api.Authentication;
using ProductsFlow.Order.Host.Api.Http;

namespace ProductsFlow.Order.Host.Api.Endpoints.Cart.GetCart;

/// <summary>
/// Получение текущей серверной корзины покупателя (<c>GET /api/v1/cart</c>).
/// </summary>
internal sealed class GetCartEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/cart", static async (
                AuthenticatedOrderActor actor,
                [FromServices] IQueryHandler<GetCartQuery, CartView> handler,
                [FromServices] OrderHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(new GetCartQuery(actor), cancellationToken);
                return result.MatchOk(results);
            })
            .RequireAuthorization()
            .WithName("GetCart")
            .WithSummary("Возвращает текущую серверную корзину аутентифицированного покупателя")
            .WithTags(EndpointTags.Cart)
            .Produces<ApiResponse<CartView>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized);
    }
}
