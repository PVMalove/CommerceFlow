namespace ProductsFlow.Order.Domain.Repositories;

/// <summary>
/// Порт хранения state-based агрегатов заказа в транзакции PostgreSQL.
/// </summary>
public interface IOrderRepository
{
    /// <summary>
    /// Возвращает заказ по идентификатору.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Найденный заказ либо <c>null</c>.</returns>
    Task<Aggregates.Order?> GetByIdAsync(Guid orderId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает заказ с пессимистичной блокировкой до завершения текущей транзакции.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Найденный заказ либо <c>null</c>.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует.</exception>
    Task<Aggregates.Order?> GetLockedByIdAsync(Guid orderId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет состояние заказа, строки, переход саги и накопленные события в текущей транзакции.
    /// </summary>
    /// <param name="order">Заказ с изменениями и накопленными доменными событиями.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача сохранения заказа.</returns>
    Task SaveAsync(Aggregates.Order order, CancellationToken cancellationToken = default);
}
