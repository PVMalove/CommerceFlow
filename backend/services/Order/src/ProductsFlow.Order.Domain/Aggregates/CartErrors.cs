using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Order.Domain.Aggregates;

/// <summary>
/// Ошибки операций корзины с устойчивыми кодами для клиентов.
/// </summary>
public static class CartErrors
{
    /// <summary>
    /// Возвращает ошибку: Количество должно быть положительным целым числом.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError InvalidQuantity() => DomainError.Validation("invalid_quantity",
        "Количество должно быть положительным целым числом", "quantity");

    /// <summary>
    /// Возвращает ошибку: Строка корзины не найдена.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError LineNotFound() => DomainError.NotFound("line_not_found", "Строка корзины не найдена");

    /// <summary>
    /// Возвращает ошибку: Строка корзины заблокирована активным оформлением заказа.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError LineLocked() =>
        DomainError.Conflict("line_locked", "Строка корзины заблокирована активным оформлением заказа");

    /// <summary>
    /// Возвращает ошибку: Корзина уже заблокирована оформлением заказа.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError CheckoutAlreadyInProgress() => DomainError.Conflict("checkout_already_in_progress",
        "Корзина уже заблокирована оформлением заказа");

    /// <summary>
    /// Возвращает ошибку нарушения инвариантов нового агрегата.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_cart_identity</c>.</returns>
    public static DomainError InvalidIdentity() =>
        DomainError.Validation("invalid_cart_identity", "Некорректные идентификаторы или состав агрегата");
}
