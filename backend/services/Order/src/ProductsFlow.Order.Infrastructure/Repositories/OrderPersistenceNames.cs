using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Infrastructure.Repositories;

internal static class OrderPersistenceNames
{
    /// <summary>
    /// Преобразует этап саги в строковое значение, используемое PostgreSQL.
    /// </summary>
    /// <param name="step">Этап саги для преобразования в строковый контракт.</param>
    /// <returns>Значение в формате, принятом сохранённым или межсервисным контрактом.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Передан неизвестный этап саги.</exception>
    public static string Format(SagaStep step) => step switch
    {
        SagaStep.AwaitingReservation => "awaiting_reservation",
        SagaStep.ReservationFailed => "reservation_failed",
        SagaStep.AwaitingAuthorization => "awaiting_authorization",
        SagaStep.AwaitingAllocation => "awaiting_allocation",
        SagaStep.AwaitingCapture => "awaiting_capture",
        SagaStep.Captured => "captured",
        SagaStep.Compensating => "compensating",
        SagaStep.Compensated => "compensated",
        _ => throw new ArgumentOutOfRangeException(nameof(step))
    };

    /// <summary>
    /// Восстанавливает этап саги из сохранённого строкового значения.
    /// </summary>
    /// <param name="value">Входное значение для проверки или преобразования.</param>
    /// <returns>Значение в формате, принятом сохранённым или межсервисным контрактом.</returns>
    /// <exception cref="InvalidDataException">Хранилище содержит неизвестное имя этапа саги.</exception>
    public static SagaStep ParseStep(string value) => value switch
    {
        "awaiting_reservation" => SagaStep.AwaitingReservation,
        "reservation_failed" => SagaStep.ReservationFailed,
        "awaiting_authorization" => SagaStep.AwaitingAuthorization,
        "awaiting_allocation" => SagaStep.AwaitingAllocation,
        "awaiting_capture" => SagaStep.AwaitingCapture,
        "captured" => SagaStep.Captured,
        "compensating" => SagaStep.Compensating,
        "compensated" => SagaStep.Compensated,
        _ => throw new InvalidDataException("Unknown order saga step.")
    };

    /// <summary>
    /// Восстанавливает статус заказа из сохранённого строкового значения.
    /// </summary>
    /// <param name="value">Входное значение для проверки или преобразования.</param>
    /// <returns>Значение в формате, принятом сохранённым или межсервисным контрактом.</returns>
    /// <exception cref="InvalidDataException">Хранилище содержит неизвестное имя статуса заказа.</exception>
    public static OrderStatus ParseStatus(string value) => value switch
    {
        "pending" => OrderStatus.Pending,
        "completed" => OrderStatus.Completed,
        "cancelled" => OrderStatus.Cancelled,
        "expired" => OrderStatus.Expired,
        "failed" => OrderStatus.Failed,
        _ => throw new InvalidDataException("Unknown order status.")
    };
}
