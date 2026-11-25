namespace ProductsFlow.Order.Domain.Enums;

/// <summary>
/// Этап конечного автомата оркестрации саги оформления заказа.
/// </summary>
public enum SagaStep
{
    /// <summary>
    /// Ожидается результат резервирования товаров на складе (<c>Inventory</c>).
    /// </summary>
    AwaitingReservation,

    /// <summary>
    /// Ни один товар не был зарезервирован; дальнейшие шаги саги не выполняются.
    /// </summary>
    ReservationFailed,

    /// <summary>
    /// Ожидается результат авторизации (hold) суммы у платёжного провайдера (<c>Payment</c>).
    /// </summary>
    AwaitingAuthorization,

    /// <summary>
    /// Ожидается выделение зарезервированных товаров (<c>Inventory</c>).
    /// </summary>
    AwaitingAllocation,

    /// <summary>
    /// Ожидается подтверждение списания средств (<c>Payment</c>); отмена на этом этапе запрещена.
    /// </summary>
    AwaitingCapture,

    /// <summary>
    /// Списание средств подтверждено, заказ завершён.
    /// </summary>
    Captured,

    /// <summary>
    /// Выполняются компенсационные команды (освобождение резерва и/или отмена авторизации).
    /// </summary>
    Compensating,

    /// <summary>
    /// Все требуемые компенсационные шаги завершены.
    /// </summary>
    Compensated
}
