using OrderAggregate = ProductsFlow.Order.Domain.Aggregates.Order;

namespace ProductsFlow.Order.Application.Abstractions;

/// <summary>
/// Порт read-only чтения заказов без открытия write-транзакции (поддерживает маршрутизацию на PostgreSQL read-replica).
/// </summary>
public interface IOrderReadStore
{
    /// <summary>
    /// Загружает заказ по идентификатору в read-only режиме без блокировок.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Найденный агрегат заказа либо <c>null</c>.</returns>
    Task<OrderAggregate?> GetByIdAsync(Guid orderId, CancellationToken cancellationToken = default);
}
