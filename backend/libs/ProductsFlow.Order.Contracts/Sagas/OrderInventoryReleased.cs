namespace ProductsFlow.Order.Contracts.Sagas;

/// <summary>
/// Подтверждает освобождение резервов заказа.
/// </summary>
/// <param name="CorrelationId">Идентификатор заказа.</param>
/// <param name="CompensationVersion">Версия из команды освобождения, которую подтверждает участник.</param>
public sealed record OrderInventoryReleased(Guid CorrelationId, int CompensationVersion = 0);
