namespace ProductsFlow.Order.Domain.Enums;

/// <summary>
/// Состояние жизненного цикла агрегата заказа.
/// </summary>
public enum OrderStatus
{
    /// <summary>
    /// Заказ находится в процессе оркестрации саги оформления.
    /// </summary>
    Pending,

    /// <summary>
    /// Списание подтверждено, заказ успешно завершён.
    /// </summary>
    Completed,

    /// <summary>
    /// Заказ отменён покупателем до этапа списания.
    /// </summary>
    Cancelled,

    /// <summary>
    /// Срок резервирования истёк до завершения оформления.
    /// </summary>
    Expired,

    /// <summary>
    /// Оформление завершилось неуспешно (отсутствуют товары или отказ оплаты).
    /// </summary>
    Failed
}
