namespace ProductsFlow.Order.Domain.Repositories;

/// <summary>
/// Хранение заказов через границу инфраструктуры сервиса.
/// </summary>
public interface IOrderRepository
{
    /// <summary>
    /// Возвращает запись по идентификатору.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    Task<Aggregates.Order?> GetByIdAsync(Guid orderId, CancellationToken ct = default);

    /// <summary>
    /// Возвращает заказ с блокировкой до завершения текущей транзакции.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует; блокировка вне транзакции недопустима.</exception>
    Task<Aggregates.Order?> GetLockedByIdAsync(Guid orderId, CancellationToken ct = default);

    /// <summary>
    /// Сохраняет подготовленные изменения в текущей транзакции без её фиксации.
    /// </summary>
    /// <param name="order">Заказ с изменениями и накопленными событиями.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task SaveAsync(Aggregates.Order order, CancellationToken ct = default);
}
