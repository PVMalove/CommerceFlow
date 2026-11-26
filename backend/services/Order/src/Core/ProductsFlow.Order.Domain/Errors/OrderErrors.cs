using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Order.Domain.Errors;

/// <summary>
/// Именованные фабрики доменных ошибок заказа, товарных строк, денежных расчётов и переходов оркестратора саги.
/// Все коды ошибок устойчивы в формате <c>snake_case</c>.
/// </summary>
public static class OrderErrors
{
    /// <summary>
    /// Возвращает ошибку нарушения инвариантов агрегата заказа.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_order</c>.</returns>
    public static DomainError InvalidOrder() =>
        DomainError.Validation("invalid_order", "Некорректные идентификаторы или состав агрегата заказа");

    /// <summary>
    /// Возвращает ошибку пустого идентификатора заказа.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_order_id</c>.</returns>
    public static DomainError InvalidOrderId() =>
        DomainError.Validation("invalid_order_id", "Идентификатор заказа не может быть пустым", "order_id");

    /// <summary>
    /// Возвращает ошибку пустого идентификатора покупателя.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_customer_id</c>.</returns>
    public static DomainError InvalidCustomerId() =>
        DomainError.Validation("invalid_customer_id", "Идентификатор покупателя не может быть пустым", "user_id");

    /// <summary>
    /// Возвращает ошибку пустого идентификатора строки заказа.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_order_line_id</c>.</returns>
    public static DomainError InvalidOrderLineId() =>
        DomainError.Validation("invalid_order_line_id", "Идентификатор строки заказа не может быть пустым", "line_id");

    /// <summary>
    /// Возвращает ошибку пустого идентификатора товара.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_product_id</c>.</returns>
    public static DomainError InvalidProductId() =>
        DomainError.Validation("invalid_product_id", "Идентификатор товара не может быть пустым", "product_id");

    /// <summary>
    /// Возвращает ошибку пустого идентификатора платёжной авторизации PSP.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_payment_authorization_id</c>.</returns>
    public static DomainError InvalidPaymentAuthorizationId() =>
        DomainError.Validation("invalid_payment_authorization_id",
            "Идентификатор платёжной авторизации не может быть пустым", "authorization_id");

    /// <summary>
    /// Возвращает ошибку некорректного количества товара в строке.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_line_quantity</c>.</returns>
    public static DomainError InvalidLineQuantity() =>
        DomainError.Validation("invalid_line_quantity", "Количество единиц товара должно быть положительным",
            "quantity");

    /// <summary>
    /// Возвращает ошибку переполнения количества товара при объединении строк.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>line_quantity_overflow</c>.</returns>
    public static DomainError LineQuantityOverflow() =>
        DomainError.Validation("line_quantity_overflow",
            "Суммарное количество единиц товара превышает допустимый предел",
            "quantity");

    /// <summary>
    /// Возвращает ошибку отрицательной или некорректной денежной суммы.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_money</c>.</returns>
    public static DomainError InvalidMoney() =>
        DomainError.Validation("invalid_money", "Денежная сумма должна быть неотрицательной", "amount");

    /// <summary>
    /// Возвращает ошибку переполнения при вычислении денежной суммы заказа или переводе в копейки.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>money_overflow</c>.</returns>
    public static DomainError MoneyOverflow() =>
        DomainError.Validation("money_overflow", "Денежная сумма заказа превышает допустимый диапазон", "amount");

    /// <summary>
    /// Возвращает ошибку некорректных параметров товарной строки заказа.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_order_line</c>.</returns>
    public static DomainError InvalidOrderLine() =>
        DomainError.Validation("invalid_order_line", "Некорректные идентификаторы, количество или цена строки заказа");

    /// <summary>
    /// Возвращает ошибку неинициализированной временной метки (<c>default(DateTimeOffset)</c>).
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_timestamp</c>.</returns>
    public static DomainError InvalidTimestamp() =>
        DomainError.Validation("invalid_timestamp", "Требуется явная временная метка события или операции",
            "occurred_at");

    /// <summary>
    /// Возвращает ошибку пустого идентификатора причины события (<c>causation_id</c>).
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_causation_id</c>.</returns>
    public static DomainError InvalidCausationId() =>
        DomainError.Validation("invalid_causation_id", "Идентификатор причины события не может быть пустым",
            "causation_id");
}
