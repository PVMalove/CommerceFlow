using ProductsFlow.Catalog.Domain.Specifications;

namespace ProductsFlow.Catalog.Domain.Repositories;

/// <summary>
/// Локальная проекция владельцев с защитой от повторных и запоздалых событий.
/// </summary>
public interface IOwnerReadModel
{
    /// <summary>
    /// Возвращает последнее известное состояние владельца.
    /// </summary>
    /// <param name="userId">Идентификатор владельца.</param>
    /// <param name="cancellationToken">Токен отмены чтения.</param>
    /// <returns>Снимок либо <c>null</c>, если владелец ещё неизвестен.</returns>
    Task<OwnerSnapshot?> GetAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Пакетно возвращает последние известные состояния владельцев одним запросом (<c>WHERE user_id IN (...)</c>).
    /// </summary>
    /// <param name="userIds">Коллекция идентификаторов владельцев.</param>
    /// <param name="cancellationToken">Токен отмены чтения.</param>
    /// <returns>Словарь найденных снимков владельцев.</returns>
    async Task<IReadOnlyDictionary<Guid, OwnerSnapshot>> GetBatchAsync(
        IReadOnlyCollection<Guid> userIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        var result = new Dictionary<Guid, OwnerSnapshot>(userIds.Count);
        foreach (var userId in userIds)
        {
            if (userId == Guid.Empty || result.ContainsKey(userId))
            {
                continue;
            }

            var owner = await GetAsync(userId, cancellationToken);
            if (owner is not null)
            {
                result[userId] = owner;
            }
        }

        return result;
    }

    /// <summary>Читает и блокирует состояние до завершения транзакции записи.</summary>
    /// <param name="userId">Идентификатор инициатора.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>Последнее состояние либо <c>null</c>, если инициатор неизвестен.</returns>
    Task<OwnerSnapshot?> LockForWriteAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Применяет частичное изменение по отдельным версиям роли и активности.
    /// </summary>
    /// <param name="userId">Непустой идентификатор владельца.</param>
    /// <param name="role">Новая роль; <c>null</c> сохраняет известную роль или выбирает <c>user</c> при вставке.</param>
    /// <param name="isActive">Новая активность; <c>null</c> сохраняет известное значение; неизвестная активность при вставке считается <c>false</c>.</param>
    /// <param name="outboxId">Неотрицательная версия; <c>0</c> проигрывает любому настоящему событию.</param>
    /// <param name="cancellationToken">Токен отмены записи.</param>
    /// <returns><c>true</c> при вставке или обновлении; <c>false</c> если событие не обновляет ни одного поля.</returns>
    Task<bool> ApplyAsync(
        Guid userId,
        string? role,
        bool? isActive,
        long outboxId,
        CancellationToken cancellationToken = default);
}
