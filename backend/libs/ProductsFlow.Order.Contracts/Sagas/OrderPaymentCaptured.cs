namespace ProductsFlow.Order.Contracts.Sagas;

/// <summary>
/// Подтверждает успешное списание конкретной авторизации.
/// </summary>
/// <param name="CorrelationId">Идентификатор заказа.</param>
/// <param name="AuthorizationId">Идентификатор списанной авторизации.</param>
public sealed record OrderPaymentCaptured(Guid CorrelationId, Guid AuthorizationId);
