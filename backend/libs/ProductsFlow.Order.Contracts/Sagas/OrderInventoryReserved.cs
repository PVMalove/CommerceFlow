namespace ProductsFlow.Order.Contracts.Sagas;

/// <summary>
/// Результат резервирования; пустой список означает отсутствие доступных товаров.
/// </summary>
/// <param name="CorrelationId">Идентификатор заказа.</param>
/// <param name="ConfirmedProductIds">Товары, для которых создан резерв.</param>
public sealed record OrderInventoryReserved(Guid CorrelationId, Guid[] ConfirmedProductIds);
