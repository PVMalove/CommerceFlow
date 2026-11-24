namespace ProductsFlow.Order.Domain.ValueObjects;

/// <summary>
/// Допустимые состояния или результаты саги оформления.
/// </summary>
public enum SagaStep
{
    /// <summary>
    /// Ожидается результат резервирования.
    /// </summary>
    AwaitingReservation,

    /// <summary>
    /// Ни один товар не был зарезервирован.
    /// </summary>
    ReservationFailed,

    /// <summary>
    /// Ожидается результат авторизации.
    /// </summary>
    AwaitingAuthorization,

    /// <summary>
    /// Ожидается выделение товаров.
    /// </summary>
    AwaitingAllocation,

    /// <summary>
    /// Ожидается результат списания.
    /// </summary>
    AwaitingCapture,

    /// <summary>
    /// Списание подтверждено.
    /// </summary>
    Captured,

    /// <summary>
    /// Выполняются компенсационные операции.
    /// </summary>
    Compensating,

    /// <summary>
    /// Компенсация завершена.
    /// </summary>
    Compensated
}
