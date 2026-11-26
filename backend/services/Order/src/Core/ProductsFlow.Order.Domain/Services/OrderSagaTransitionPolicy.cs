using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Services;

/// <summary>
/// Доменная политика допустимости переходов конечного автомата оркестратора саги <see cref="Aggregates.Order"/>.
/// Инкапсулирует инварианты отмены, истечения резерва, поздней авторизации и выбора причины отказа.
/// </summary>
public static class OrderSagaTransitionPolicy
{
    /// <summary>
    /// Определяет, допускается ли отмена покупателем или истечение резерва для текущего состояния заказа.
    /// После перехода к этапу списания (<see cref="SagaStep.AwaitingCapture"/>) отмена и истечение запрещены.
    /// </summary>
    /// <param name="status">Текущий статус заказа.</param>
    /// <param name="step">Текущий этап оркестрации саги.</param>
    /// <returns><c>true</c>, если заказ ожидает завершения шагов до списания; иначе <c>false</c>.</returns>
    public static bool CanCancelOrExpire(OrderStatus status, SagaStep step) =>
        status == OrderStatus.Pending
        && step is SagaStep.AwaitingReservation or SagaStep.AwaitingAuthorization or SagaStep.AwaitingAllocation;

    /// <summary>
    /// Определяет, требуется ли немедленный переход к компенсации при отмене на указанном этапе саги.
    /// На этапе <see cref="SagaStep.AwaitingReservation"/> компенсация откладывается до получения ответа склада.
    /// </summary>
    /// <param name="currentStep">Этап саги в момент отмены.</param>
    /// <returns><c>true</c>, если нужно сразу перевести сагу в <see cref="SagaStep.Compensating"/>.</returns>
    public static bool RequiresImmediateCompensationOnCancel(SagaStep currentStep) =>
        currentStep != SagaStep.AwaitingReservation;

    /// <summary>
    /// Определяет, можно ли зафиксировать идентификатор поздней авторизации PSP для отменённого или истёкшего заказа.
    /// Поздняя авторизация записывается строго один раз.
    /// </summary>
    /// <param name="status">Текущий статус заказа.</param>
    /// <param name="existingAuthorizationId">Уже сохранённый идентификатор авторизации либо <c>null</c>.</param>
    /// <returns><c>true</c>, если запись поздней авторизации допустима.</returns>
    public static bool
        CanRecordLateAuthorization(OrderStatus status, PaymentAuthorizationId? existingAuthorizationId) =>
        status is OrderStatus.Cancelled or OrderStatus.Expired && existingAuthorizationId is null;

    /// <summary>
    /// Сопоставляет неуспешный исход авторизации платежа с канонической причиной отказа <see cref="OrderFailureReason"/>.
    /// </summary>
    /// <param name="outcome">Исход авторизации PSP (отклонение или таймаут).</param>
    /// <returns>Типизированная причина отказа заказа.</returns>
    public static OrderFailureReason ResolveAuthorizationFailureReason(AuthorizationOutcome outcome) =>
        outcome == AuthorizationOutcome.Declined
            ? OrderFailureReason.PaymentDeclined
            : OrderFailureReason.PaymentTimedOut;
}
