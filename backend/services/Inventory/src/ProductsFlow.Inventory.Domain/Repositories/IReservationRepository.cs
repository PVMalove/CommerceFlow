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
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    Task<Reservation?> GetByOrderIdAsync(Guid orderId, CancellationToken ct = default);

    /// <summary>
    /// Создаёт резерв только при отсутствии записи для этого заказа.
    /// </summary>
    /// <param name="reservation">Резерв с изменениями и накопленными событиями.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns><c>true</c> при вставке новой записи; <c>false</c>, если идентификатор уже зарегистрирован.</returns>
    Task<bool> TryCreateAsync(Reservation reservation, CancellationToken ct = default);

    /// <summary>
    /// Блокирует просроченные активные резервы для последующей обработки в текущей транзакции.
    /// </summary>
    /// <param name="now">Текущее время для расчёта срока действия или готовности отправки.</param>
    /// <param name="limit">Максимальное количество записей в странице или пакете.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Снимок найденных записей; пустая коллекция, если подходящих записей нет.</returns>
    Task<IReadOnlyList<Reservation>> ClaimExpiredAsync(DateTimeOffset now, int limit, CancellationToken ct = default);

    /// <summary>
    /// Сохраняет подготовленные изменения в текущей транзакции без её фиксации.
    /// </summary>
    /// <param name="reservation">Резерв с изменениями и накопленными событиями.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task SaveAsync(Reservation reservation, CancellationToken ct = default);
}
