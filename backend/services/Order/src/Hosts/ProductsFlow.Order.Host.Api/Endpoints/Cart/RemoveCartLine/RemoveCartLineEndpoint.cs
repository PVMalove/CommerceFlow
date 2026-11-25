using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Order.Application.Cart.Commands;
using ProductsFlow.Order.Host.Api.Authentication;
using ProductsFlow.Order.Host.Api.Http;

namespace ProductsFlow.Order.Host.Api.Endpoints.Cart.RemoveCartLine;

/// <summary>
/// Удаление свободной строки из серверной корзины (<c>DELETE /api/v1/cart/lines/{cartLineId}</c>).
/// </summary>
internal sealed class RemoveCartLineEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapDelete("/api/v1/cart/lines/{cartLineId}", static async (
                Guid cartLineId,
                AuthenticatedOrderActor actor,
                [FromServices] ICommandHandler<RemoveCartLineCommand> handler,
                [FromServices] OrderHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(new RemoveCartLineCommand(actor, cartLineId), cancellationToken);
                return result.MatchUnit(results);
            })
            .RequireAuthorization()
            .WithName("RemoveCartLine")
            .WithSummary("Удаляет свободную строку из серверной корзины покупателя")
            .WithTags(EndpointTags.Cart)
            .Produces<ApiResponse<object?>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity);
    }
}
