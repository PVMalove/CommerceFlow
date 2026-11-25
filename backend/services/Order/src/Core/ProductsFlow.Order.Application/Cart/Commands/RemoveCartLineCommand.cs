using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;

namespace ProductsFlow.Order.Application.Cart.Commands;

/// <summary>
/// Команда удаления свободной строки из серверной корзины покупателя.
/// </summary>
/// <param name="Actor">Аутентифицированный покупатель.</param>
/// <param name="CartLineId">Идентификатор удаляемой строки корзины.</param>
public sealed record RemoveCartLineCommand(Actor Actor, Guid CartLineId) : ICommand;
