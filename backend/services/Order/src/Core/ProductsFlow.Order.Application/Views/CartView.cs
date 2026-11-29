namespace ProductsFlow.Order.Application.Views;

/// <summary>
/// Прикладное представление серверной корзины покупателя.
/// </summary>
/// <param name="Id">Идентификатор корзины либо <see cref="Guid.Empty"/> для ещё не созданной пустой корзины.</param>
/// <param name="UserId">Идентификатор покупателя.</param>
/// <param name="CreatedAtUtc">Время создания корзины в UTC либо <c>null</c>, если корзина ещё не инициализирована.</param>
/// <param name="HasLockedLines">Признак наличия строк, заблокированных активным оформлением заказа.</param>
/// <param name="Lines">Строки корзины.</param>
/// <param name="CartVersion">Непрозрачный UUID версии состояния корзины (<c>null</c> для несозданной корзины).</param>
public sealed record CartView(
    Guid Id,
    Guid UserId,
    DateTimeOffset? CreatedAtUtc,
    bool HasLockedLines,
    IReadOnlyList<CartLineView> Lines,
    Guid? CartVersion = null);
