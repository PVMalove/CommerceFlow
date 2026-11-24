namespace ProductsFlow.Order.Contracts.Sagas;

/// <summary>
/// Подтверждает отмену конкретной авторизации.
/// </summary>
/// <param name="CorrelationId">Идентификатор заказа.</param>
/// <param name="AuthorizationId">Идентификатор отменённой авторизации.</param>
public sealed record OrderPaymentVoided(Guid CorrelationId, Guid AuthorizationId);
