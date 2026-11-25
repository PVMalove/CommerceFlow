using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Order.Application.Cart.Commands;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Host.Api.Authentication;
using ProductsFlow.Order.Host.Api.Filters;
using ProductsFlow.Order.Host.Api.Http;

namespace ProductsFlow.Order.Host.Api.Endpoints.Cart.UpdateCartLineQuantity;

/// <summary>
/// Изменение количества единиц товара в свободной строке корзины (<c>PUT /api/v1/cart/lines/{cartLineId}</c>).
/// </summary>
internal sealed class UpdateCartLineQuantityEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("/api/v1/cart/lines/{cartLineId}", static async (
                Guid cartLineId,
                UpdateCartLineQuantityRequest request,
                AuthenticatedOrderActor actor,
                [FromServices] ICommandHandler<UpdateCartLineQuantityCommand, CartView> handler,
                [FromServices] OrderHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(request.ToCommand(actor, cartLineId), cancellationToken);
                return result.MatchOk(results);
            })
            .RequireAuthorization()
            .WithRequestValidation<UpdateCartLineQuantityRequest>()
            .WithName("UpdateCartLineQuantity")
            .WithSummary("Обновляет количество единиц в свободной строке серверной корзины")
            .WithTags(EndpointTags.Cart)
            .Produces<ApiResponse<CartView>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity);
    }
}
