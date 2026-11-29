using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;

namespace ProductsFlow.Order.Application.Checkout;

/// <summary>
/// Запрос предварительной котировки суммы корзины покупателя для подтверждённой версии <paramref name="CartVersion"/>.
/// </summary>
/// <param name="Actor">Подтверждённый покупатель.</param>
/// <param name="CartVersion">Непрозрачный UUID версии корзины из <c>GET /cart</c>.</param>
/// <param name="BearerToken">Токен покупателя для пакетной котировки Catalog.</param>
public sealed record GetCheckoutQuoteQuery(
    Actor Actor,
    Guid CartVersion,
    string BearerToken) : IQuery<CheckoutQuoteView>
{
    /// <inheritdoc />
    public override string ToString() => $"GetCheckoutQuoteQuery {{ UserId = {Actor?.Id ?? Guid.Empty} }}";
}
