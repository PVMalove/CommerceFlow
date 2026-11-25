namespace ProductsFlow.Order.Domain.Enums;

/// <summary>
/// Результат обработки события освобождения или истечения резерва агрегатом заказа.
/// </summary>
public enum ReservationReleaseOutcome
{
    /// <summary>
    /// Сообщение не изменяет текущее состояние заказа (идемпотентно проигнорировано).
    /// </summary>
    Ignored,

    /// <summary>
    /// Освобождение резерва завершило этап компенсации саги.
    /// </summary>
    CompensationCompleted,

    /// <summary>
    /// Срок резерва истёк после изъятия подтверждённых строк из корзины (требуется возврат строк).
    /// </summary>
    ExpiredLinesTaken,

    /// <summary>
    /// Срок резерва истёк, пока строки оставались заблокированными в корзине (требуется разблокировка).
    /// </summary>
    ExpiredLinesLocked
}
