namespace ProductsFlow.Order.Contracts.Sagas;

/// <summary>
/// Сообщает итог саги; завершённое состояние сохраняется для поздних сообщений.
/// </summary>
/// <param name="CorrelationId">Идентификатор заказа.</param>
/// <param name="Completed">Заказ успешно оплачен.</param>
/// <param name="Reason">Причина отмены или ошибки.</param>
public sealed record OrderSagaFinished(Guid CorrelationId, bool Completed, string? Reason);
