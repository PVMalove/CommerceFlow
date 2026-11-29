using CartAggregate = ProductsFlow.Order.Domain.Aggregates.Cart;

namespace ProductsFlow.Order.Application.Views;

/// <summary>
/// Проецирует агрегат <see cref="CartAggregate"/> в неизменяемый <see cref="CartView"/>.
/// </summary>
public sealed class CartViewMapper
{
    /// <summary>
    /// Преобразует агрегат корзины в прикладное представление.
    /// </summary>
    /// <param name="cart">Агрегат корзины.</param>
    /// <returns>Прикладное представление <see cref="CartView"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cart"/> равен <c>null</c>.</exception>
    public CartView Map(CartAggregate cart)
    {
        ArgumentNullException.ThrowIfNull(cart);

        var lines = new CartLineView[cart.Lines.Count];
        for (var index = 0; index < cart.Lines.Count; index++)
        {
            var line = cart.Lines[index];
            lines[index] = new CartLineView(
                line.Id.Value,
                line.ProductId.Value,
                line.Quantity.Value,
                line.AddedAtUtc,
                line.LockedByOrderId?.Value,
                line.UnavailableReason);
        }

        return new CartView(
            cart.Id.Value,
            cart.UserId.Value,
            cart.CreatedAtUtc,
            cart.HasLockedLines,
            lines,
            cart.Version);
    }

    /// <summary>
    /// Возвращает пустое представление корзины для пользователя, ещё не добавлявшего товары.
    /// </summary>
    /// <param name="userId">Идентификатор пользователя.</param>
    /// <returns>Пустой <see cref="CartView"/> без создания записи в БД.</returns>
    public CartView Empty(Guid userId) => new(
        Guid.Empty,
        userId,
        CreatedAtUtc: null,
        HasLockedLines: false,
        Lines: Array.Empty<CartLineView>());
}
