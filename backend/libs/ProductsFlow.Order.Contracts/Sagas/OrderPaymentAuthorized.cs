namespace ProductsFlow.Order.Contracts.Sagas;

/// <summary>
/// Результат авторизации платежа; отказ не содержит идентификатора авторизации.
/// </summary>
/// <param name="CorrelationId">Идентификатор заказа.</param>
/// <param name="AuthorizationId">Идентификатор успешной авторизации или null при отказе.</param>
public sealed record OrderPaymentAuthorized(Guid CorrelationId, Guid? AuthorizationId);
