namespace ProductsFlow.Order.Domain.ValueObjects;

/// <summary>
/// Допустимые состояния или результаты заказа.
/// </summary>
public enum OrderStatus
{
    /// <summary>
    /// Заказ находится в процессе оформления.
    /// </summary>
    Pending,

    /// <summary>
    /// Заказ завершён успешно.
    /// </summary>
    Completed,

    /// <summary>
    /// Заказ отменён покупателем.
    /// </summary>
    Cancelled,

    /// <summary>
    /// Срок действия истёк.
    /// </summary>
    Expired,

    /// <summary>
    /// Оформление завершилось с ошибкой.
    /// </summary>
    Failed
}
