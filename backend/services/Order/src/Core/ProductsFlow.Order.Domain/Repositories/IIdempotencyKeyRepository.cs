using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Repositories;

/// <summary>
/// Порт хранения ключей идемпотентности оформления заказа.
/// </summary>
public interface IIdempotencyKeyRepository
{
    /// <summary>
    /// Возвращает запись идемпотентности, ограниченную покупателем и ключом.
    /// </summary>
    /// <param name="userId">Идентификатор покупателя.</param>
    /// <param name="key">Ключ идемпотентности оформления.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись либо <c>null</c>.</returns>
    Task<IdempotencyKeyRecord?> GetAsync(Guid userId, string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет неизменяемую запись ключа оформления в текущей транзакции.
    /// </summary>
    /// <param name="record">Запись ключа идемпотентности.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача сохранения записи.</returns>
    Task SaveAsync(IdempotencyKeyRecord record, CancellationToken cancellationToken = default);
}
