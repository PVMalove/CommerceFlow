using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Application.Views;

namespace ProductsFlow.Order.Application.Cart.Commands;

/// <summary>
/// Команда добавления товара в серверную корзину покупателя (или увеличения количества свободной строки).
/// </summary>
/// <param name="Actor">Аутентифицированный покупатель.</param>
/// <param name="ProductId">Идентификатор добавляемого товара.</param>
/// <param name="Quantity">Положительное количество единиц товара.</param>
public sealed record AddCartLineCommand(Actor Actor, Guid ProductId, int Quantity) : ICommand<CartView>;
