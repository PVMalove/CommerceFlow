using ProductsFlow.Inventory.Domain.Aggregates;

namespace ProductsFlow.Inventory.Domain.Repositories;

/// <summary>
/// Хранение резервов через границу инфраструктуры сервиса.
/// </summary>
public interface IReservationRepository
{
    /// <summary>
    /// Возвращает резерв заказа с блокировкой для изменения в текущей транзакции.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    Task<Reservation?> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Создаёт резерв только при отсутствии записи для этого заказа.
    /// </summary>
    /// <param name="reservation">Резерв с изменениями и накопленными событиями.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns><c>true</c> при вставке новой записи; <c>false</c>, если идентификатор уже зарегистрирован.</returns>
    Task<bool> TryCreateAsync(Reservation reservation, CancellationToken cancellationToken = default);

    /// <summary>
    /// Блокирует просроченные активные резервы для последующей обработки в текущей транзакции.
    /// </summary>
    /// <param name="now">Текущее время в UTC для расчёта истечения TTL.</param>
    /// <param name="limit">Максимальное количество записей в пакете.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Снимок найденных записей; пустая коллекция, если подходящих записей нет.</returns>
    Task<IReadOnlyList<Reservation>> ClaimExpiredAsync(
        DateTimeOffset now,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет подготовленные изменения в текущей транзакции без её фиксации.
    /// </summary>
    /// <param name="reservation">Резерв с изменениями и накопленными событиями.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task SaveAsync(Reservation reservation, CancellationToken cancellationToken = default);
}
