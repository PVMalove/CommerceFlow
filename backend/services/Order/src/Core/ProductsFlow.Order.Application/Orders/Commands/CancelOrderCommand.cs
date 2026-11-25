using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Application.Views;

namespace ProductsFlow.Order.Application.Orders.Commands;

/// <summary>
/// Команда отмены заказа покупателем (или администратором) до точки невозврата (<c>AwaitingCapture</c>).
/// </summary>
/// <param name="Actor">Аутентифицированный субъект запроса.</param>
/// <param name="OrderId">Идентификатор отменяемого заказа.</param>
public sealed record CancelOrderCommand(Actor Actor, Guid OrderId) : ICommand<OrderView>;
