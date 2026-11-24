namespace ProductsFlow.Order.Contracts.Sagas;

/// <summary>
/// Доставляет сохранённый таймаут; устаревший TimeoutId игнорируется.
/// </summary>
/// <param name="CorrelationId">Идентификатор заказа.</param>
/// <param name="TimeoutId">Версия таймера.</param>
public sealed record OrderSagaTimeout(Guid CorrelationId, Guid TimeoutId);
