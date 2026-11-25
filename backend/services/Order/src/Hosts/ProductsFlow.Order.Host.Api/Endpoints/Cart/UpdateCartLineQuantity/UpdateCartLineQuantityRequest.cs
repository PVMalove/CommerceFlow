using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Application.Cart.Commands;

namespace ProductsFlow.Order.Host.Api.Endpoints.Cart.UpdateCartLineQuantity;

/// <summary>
/// HTTP-запрос обновления количества единиц товара в строке корзины (<c>PUT /api/v1/cart/lines/{cartLineId}</c>).
/// </summary>
/// <param name="Quantity">Новое количество единиц товара.</param>
internal sealed record UpdateCartLineQuantityRequest(int? Quantity = null)
{
    public UpdateCartLineQuantityCommand ToCommand(Actor actor, Guid cartLineId) =>
        new(actor, cartLineId, Quantity!.Value);
}
