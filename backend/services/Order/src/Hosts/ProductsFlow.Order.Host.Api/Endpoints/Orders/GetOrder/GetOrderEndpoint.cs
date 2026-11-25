using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Order.Application.Orders.Queries;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Host.Api.Authentication;
using ProductsFlow.Order.Host.Api.Http;

namespace ProductsFlow.Order.Host.Api.Endpoints.Orders.GetOrder;

/// <summary>
/// Получение заказа по идентификатору (<c>GET /api/v1/orders/{orderId}</c>).
/// </summary>
internal sealed class GetOrderEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/orders/{orderId}", static async (
                Guid orderId,
                AuthenticatedOrderActor actor,
                [FromServices] IQueryHandler<GetOrderQuery, OrderView> handler,
                [FromServices] OrderHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(new GetOrderQuery(actor, orderId), cancellationToken);
                return result.MatchOk(results);
            })
            .RequireAuthorization()
            .WithName("GetOrder")
            .WithSummary("Возвращает заказ по идентификатору для его владельца или администратора")
            .WithTags(EndpointTags.Orders)
            .Produces<ApiResponse<OrderView>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity);
    }
}
