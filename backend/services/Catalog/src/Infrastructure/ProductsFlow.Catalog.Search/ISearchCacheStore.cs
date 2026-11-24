using StackExchange.Redis;

namespace ProductsFlow.Catalog.Search;

/// <summary>
/// Узкая абстракция над хранилищем кэша первой страницы поиска (упрощает тестирование <see cref="CachedProductSearchReader"/>
/// без живого сервера Redis).
/// </summary>
public interface ISearchCacheStore
{
    /// <summary>
    /// Читает кэшированный JSON-снимок первой страницы поиска по ключу.
    /// </summary>
    /// <param name="key">Канонический ключ кэша.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Сохранённая строка JSON либо <c>null</c> при промахе.</returns>
    Task<string?> GetStringAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет JSON-снимок первой страницы поиска с заданным TTL.
    /// </summary>
    /// <param name="key">Канонический ключ кэша.</param>
    /// <param name="payload">Сериализованный JSON-снимок страницы.</param>
    /// <param name="ttl">Срок жизни записи кэша.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Задача, завершающаяся после записи.</returns>
    Task SetStringAsync(string key, string payload, TimeSpan ttl, CancellationToken cancellationToken = default);
}

/// <summary>
/// Реализация <see cref="ISearchCacheStore"/> поверх единого <c>Singleton</c> <see cref="IConnectionMultiplexer"/>.
/// </summary>
/// <param name="multiplexer">Долгоживущий мультиплексор подключений Redis (<c>Singleton</c>).</param>
public sealed class RedisSearchCacheStore(IConnectionMultiplexer multiplexer) : ISearchCacheStore
{
    /// <inheritdoc />
    public async Task<string?> GetStringAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var value = await multiplexer.GetDatabase().StringGetAsync(key);
        return value.HasValue ? value.ToString() : null;
    }

    /// <inheritdoc />
    public Task SetStringAsync(
        string key,
        string payload,
        TimeSpan ttl,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return multiplexer.GetDatabase().StringSetAsync(key, payload, ttl);
    }
}
