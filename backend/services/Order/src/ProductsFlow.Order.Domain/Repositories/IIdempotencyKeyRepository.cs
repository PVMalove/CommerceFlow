using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Repositories;

/// <summary>
/// Хранение ключей оформления через границу инфраструктуры сервиса.
/// </summary>
public interface IIdempotencyKeyRepository
{
    /// <summary>
    /// Возвращает запись идемпотентности, ограниченную пользователем и ключом.
    /// </summary>
    /// <param name="userId">Идентификатор пользователя.</param>
    /// <param name="key">Ключ идемпотентности операции.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    Task<IdempotencyKeyRecord?> GetAsync(Guid userId, string key, CancellationToken ct = default);

    /// <summary>
    /// Сохраняет подготовленные изменения в текущей транзакции без её фиксации.
    /// </summary>
    /// <param name="record">Неизменяемая запись ключа оформления.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task SaveAsync(IdempotencyKeyRecord record, CancellationToken ct = default);
}
