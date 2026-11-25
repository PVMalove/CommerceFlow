using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Application.Views;

namespace ProductsFlow.Order.Application.Cart.Queries;

/// <summary>
/// Запрос чтения текущего содержимого серверной корзины покупателя без блокировки строк.
/// </summary>
/// <param name="Actor">Аутентифицированный покупатель.</param>
public sealed record GetCartQuery(Actor Actor) : IQuery<CartView>;
