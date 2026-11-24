namespace ProductsFlow.Order.Contracts.Sagas;

/// <summary>
/// Возвращает подтверждённый результат сверки для конкретной авторизации.
/// </summary>
/// <param name="CorrelationId">Идентификатор заказа.</param>
/// <param name="AuthorizationId">Идентификатор проверенной авторизации.</param>
/// <param name="Outcome">Подтверждённый результат либо указание продолжать сверку.</param>
public sealed record OrderCaptureReconciled(
    Guid CorrelationId,
    Guid AuthorizationId,
    CaptureReconciliationOutcome Outcome);
