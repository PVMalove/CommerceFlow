using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Observability.Hardening;
using ProductsFlow.Order.Application.Checkout;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Host.Api.Authentication;
using ProductsFlow.Order.Host.Api.Http;

namespace ProductsFlow.Order.Host.Api.Endpoints.Orders.Checkout;

/// <summary>
/// Оформление текущей серверной корзины и атомарный запуск саги заказа (<c>POST /api/v1/orders/checkout</c>).
/// </summary>
internal sealed class CheckoutEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/orders/checkout", static async (
                CheckoutRequest request,
                [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
                AuthenticatedOrderActor actor,
                [FromServices] ICommandHandler<CheckoutCommand, OrderView> handler,
                [FromServices] OrderHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(request.ToCommand(actor, idempotencyKey), cancellationToken);
                return result.MatchCreated(results);
            })
            .RequireAuthorization()
            .RequireRateLimiting(ProductsFlowRateLimitPolicies.StrictWrite)
            .WithName("CheckoutOrder")
            .WithSummary("Оформляет серверную корзину покупателя, фиксирует заказ и запускает оркестратор саги")
            .WithTags(EndpointTags.Orders)
            .Produces<ApiResponse<OrderView>>(StatusCodes.Status201Created)
            .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);
    }
}
