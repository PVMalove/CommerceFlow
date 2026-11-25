using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Application.Views;

namespace ProductsFlow.Order.Application.Orders.Queries;

/// <summary>
/// Запрос чтения заказа по идентификатору с проверкой прав доступа (владелец или администратор).
/// </summary>
/// <param name="Actor">Аутентифицированный субъект запроса.</param>
/// <param name="OrderId">Идентификатор запрашиваемого заказа.</param>
public sealed record GetOrderQuery(Actor Actor, Guid OrderId) : IQuery<OrderView>;
