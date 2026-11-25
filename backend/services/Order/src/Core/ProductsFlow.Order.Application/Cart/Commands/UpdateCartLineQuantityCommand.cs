using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Application.Views;

namespace ProductsFlow.Order.Application.Cart.Commands;

/// <summary>
/// Команда обновления количества единиц в свободной строке серверной корзины.
/// </summary>
/// <param name="Actor">Аутентифицированный покупатель.</param>
/// <param name="CartLineId">Идентификатор изменяемой строки корзины.</param>
/// <param name="Quantity">Новое положительное количество единиц товара.</param>
public sealed record UpdateCartLineQuantityCommand(Actor Actor, Guid CartLineId, int Quantity) : ICommand<CartView>;
