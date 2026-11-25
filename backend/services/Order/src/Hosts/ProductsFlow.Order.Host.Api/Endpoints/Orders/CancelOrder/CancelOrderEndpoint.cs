using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Order.Application.Orders.Commands;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Host.Api.Authentication;
using ProductsFlow.Order.Host.Api.Http;

namespace ProductsFlow.Order.Host.Api.Endpoints.Orders.CancelOrder;

/// <summary>
/// Отмена заказа покупателем до начала списания (<c>POST /api/v1/orders/{orderId}/cancel</c>).
/// </summary>
internal sealed class CancelOrderEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/orders/{orderId}/cancel", static async (
                Guid orderId,
                AuthenticatedOrderActor actor,
                [FromServices] ICommandHandler<CancelOrderCommand, OrderView> handler,
                [FromServices] OrderHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(new CancelOrderCommand(actor, orderId), cancellationToken);
                return result.MatchOk(results);
            })
            .RequireAuthorization()
            .WithName("CancelOrder")
            .WithSummary("Отменяет заказ до точки невозврата (AwaitingCapture) и инициирует компенсацию саги")
            .WithTags(EndpointTags.Orders)
            .Produces<ApiResponse<OrderView>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity);
    }
}
