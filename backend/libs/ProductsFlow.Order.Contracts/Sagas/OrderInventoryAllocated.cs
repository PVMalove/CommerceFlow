namespace ProductsFlow.Order.Contracts.Sagas;

/// <summary>
/// Подтверждает выделение ранее зарезервированного товара.
/// </summary>
/// <param name="CorrelationId">Идентификатор заказа.</param>
public sealed record OrderInventoryAllocated(Guid CorrelationId);
