namespace ProductsFlow.Order.Domain.ValueObjects;

/// <summary>
/// Допустимые состояния или результаты доменной операции.
/// </summary>
public enum ReservationReleaseOutcome
{
    /// <summary>
    /// Сообщение не меняет текущее состояние.
    /// </summary>
    Ignored,

    /// <summary>
    /// Освобождение завершило компенсацию.
    /// </summary>
    CompensationCompleted,

    /// <summary>
    /// Срок резерва истёк после изъятия подтверждённых строк из корзины.
    /// </summary>
    ExpiredLinesTaken,

    /// <summary>
    /// Срок резерва истёк, пока строки оставались заблокированными в корзине.
    /// </summary>
    ExpiredLinesLocked
}
