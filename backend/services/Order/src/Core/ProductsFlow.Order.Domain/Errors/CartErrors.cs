using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Order.Domain.Errors;

/// <summary>
/// Именованные фабрики доменных ошибок корзины с устойчивыми <c>snake_case</c>-кодами.
/// </summary>
public static class CartErrors
{
    /// <summary>
    /// Возвращает ошибку нарушения инвариантов идентификации корзины.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_cart_identity</c>.</returns>
    public static DomainError InvalidIdentity() =>
        DomainError.Validation("invalid_cart_identity", "Некорректные идентификаторы или состав агрегата корзины");

    /// <summary>
    /// Возвращает ошибку пустого идентификатора корзины.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_cart_id</c>.</returns>
    public static DomainError InvalidCartId() =>
        DomainError.Validation("invalid_cart_id", "Идентификатор корзины не может быть пустым", "cart_id");

    /// <summary>
    /// Возвращает ошибку пустого идентификатора строки корзины.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_cart_line_id</c>.</returns>
    public static DomainError InvalidCartLineId() =>
        DomainError.Validation("invalid_cart_line_id", "Идентификатор строки корзины не может быть пустым", "line_id");

    /// <summary>
    /// Возвращает ошибку некорректного количества товара в строке корзины.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_quantity</c>.</returns>
    public static DomainError InvalidQuantity() =>
        DomainError.Validation("invalid_quantity", "Количество должно быть положительным целым числом", "quantity");

    /// <summary>
    /// Возвращает ошибку переполнения количества товара в строке корзины.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>quantity_overflow</c>.</returns>
    public static DomainError QuantityOverflow() =>
        DomainError.Validation("quantity_overflow", "Суммарное количество товара в строке превышает предел",
            "quantity");

    /// <summary>
    /// Возвращает ошибку неинициализированной временной метки операции корзины.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_timestamp</c>.</returns>
    public static DomainError InvalidTimestamp() =>
        DomainError.Validation("invalid_timestamp", "Требуется явная временная метка операции корзины", "occurred_at");

    /// <summary>
    /// Возвращает ошибку отсутствия строки корзины.
    /// </summary>
    /// <returns>Ошибка отсутствия ресурса с кодом <c>line_not_found</c>.</returns>
    public static DomainError LineNotFound() =>
        DomainError.NotFound("line_not_found", "Строка корзины не найдена");

    /// <summary>
    /// Возвращает ошибку попытки изменить заблокированную активным заказом строку.
    /// </summary>
    /// <returns>Ошибка конфликта с кодом <c>line_locked</c>.</returns>
    public static DomainError LineLocked() =>
        DomainError.Conflict("line_locked", "Строка корзины заблокирована активным оформлением заказа");

    /// <summary>
    /// Возвращает ошибку повторной блокировки корзины при уже идущем оформлении.
    /// </summary>
    /// <returns>Ошибка конфликта с кодом <c>checkout_already_in_progress</c>.</returns>
    public static DomainError CheckoutAlreadyInProgress() =>
        DomainError.Conflict("checkout_already_in_progress", "Корзина уже заблокирована оформлением заказа");
}
