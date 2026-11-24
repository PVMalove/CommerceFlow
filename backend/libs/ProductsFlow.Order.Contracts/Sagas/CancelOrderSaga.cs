namespace ProductsFlow.Order.Contracts.Sagas;

/// <summary>
/// Запрашивает отмену заказа до начала списания.
/// </summary>
/// <param name="CorrelationId">Идентификатор заказа.</param>
public sealed record CancelOrderSaga(Guid CorrelationId);
