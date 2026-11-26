using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Application.Cart.Commands;

namespace ProductsFlow.Order.Host.Api.Endpoints.Cart.AddCartLine;

/// <summary>
/// HTTP-запрос добавления товара в корзину (<c>POST /api/v1/cart/lines</c>).
/// </summary>
/// <param name="ProductId">Идентификатор добавляемого товара.</param>
/// <param name="Quantity">Количество единиц товара.</param>
internal sealed record AddCartLineRequest(Guid? ProductId = null, int? Quantity = null)
{
    public AddCartLineCommand ToCommand(Actor actor) =>
        new(actor, ProductId ?? Guid.Empty, Quantity ?? 0);
}
