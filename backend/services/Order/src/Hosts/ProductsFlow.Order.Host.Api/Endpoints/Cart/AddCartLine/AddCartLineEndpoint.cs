using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Order.Application.Cart.Commands;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Host.Api.Authentication;
using ProductsFlow.Order.Host.Api.Filters;
using ProductsFlow.Order.Host.Api.Http;

namespace ProductsFlow.Order.Host.Api.Endpoints.Cart.AddCartLine;

/// <summary>
/// Добавление товара в серверную корзину (<c>POST /api/v1/cart/lines</c>).
/// </summary>
internal sealed class AddCartLineEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/cart/lines", static async (
                AddCartLineRequest request,
                AuthenticatedOrderActor actor,
                [FromServices] ICommandHandler<AddCartLineCommand, CartView> handler,
                [FromServices] OrderHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(request.ToCommand(actor), cancellationToken);
                return result.MatchOk(results);
            })
            .RequireAuthorization()
            .WithRequestValidation<AddCartLineRequest>()
            .WithName("AddCartLine")
            .WithSummary("Добавляет товар в корзину покупателя или увеличивает количество свободной строки")
            .WithTags(EndpointTags.Cart)
            .Produces<ApiResponse<CartView>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity);
    }
}
