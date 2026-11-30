using StackExchange.Redis;

namespace ProductsFlow.Catalog.Search;

/// <summary>
/// Узкая абстракция над хранилищем кэша первой страницы поиска и распределённой арендой
/// с проверкой токена (fencing token) при записи и освобождении.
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

    /// <summary>
    /// Пытается атомарно захватить распределённую аренду ключа (<c>SET NX PX</c>) с уникальным токеном.
    /// </summary>
    /// <param name="lockKey">Ключ аренды в Redis.</param>
    /// <param name="token">Уникальный fencing-токен владельца.</param>
    /// <param name="leaseDuration">Время жизни аренды.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns><c>true</c>, если текущая реплика стала победителем аренды.</returns>
    Task<bool> TryAcquireLeaseAsync(
        string lockKey,
        string token,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default) => Task.FromResult(true);

    /// <summary>
    /// Атомарно записывает значение кэша только если аренда <paramref name="lockKey"/> всё ещё принадлежит <paramref name="token"/>.
    /// Исключает перезапись свежего кэша запоздавшим владельцем истёкшей аренды.
    /// </summary>
    /// <param name="lockKey">Ключ аренды.</param>
    /// <param name="token">Уникальный fencing-токен владельца.</param>
    /// <param name="cacheKey">Канонический ключ кэша.</param>
    /// <param name="payload">Сериализованный JSON-снимок.</param>
    /// <param name="cacheTtl">Срок жизни записи кэша.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns><c>true</c>, если токен совпал и запись выполнена.</returns>
    async Task<bool> TrySetWithLeaseAsync(
        string lockKey,
        string token,
        string cacheKey,
        string payload,
        TimeSpan cacheTtl,
        CancellationToken cancellationToken = default)
    {
        await SetStringAsync(cacheKey, payload, cacheTtl, cancellationToken);
        return true;
    }

    /// <summary>
    /// Атомарно освобождает аренду только при совпадении <paramref name="token"/>.
    /// </summary>
    /// <param name="lockKey">Ключ аренды.</param>
    /// <param name="token">Уникальный fencing-токен владельца.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Задача освобождения аренды.</returns>
    Task ReleaseLeaseAsync(
        string lockKey,
        string token,
        CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>
/// Реализация <see cref="ISearchCacheStore"/> поверх единого <c>Singleton</c> <see cref="IConnectionMultiplexer"/>
/// с атомарными Lua-скриптами проверки fencing-токена при записи кэша и снятии аренды.
/// </summary>
/// <param name="multiplexer">Долгоживущий мультиплексор подключений Redis (<c>Singleton</c>).</param>
public sealed class RedisSearchCacheStore(IConnectionMultiplexer multiplexer) : ISearchCacheStore
{
    private const string FencedSetLua = """
                                        if redis.call('GET', KEYS[1]) == ARGV[1] then
                                            redis.call('SET', KEYS[2], ARGV[2], 'PX', ARGV[3])
                                            return 1
                                        end
                                        return 0
                                        """;

    private const string FencedReleaseLua = """
                                            if redis.call('GET', KEYS[1]) == ARGV[1] then
                                                return redis.call('DEL', KEYS[1])
                                            end
                                            return 0
                                            """;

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

    /// <inheritdoc />
    public Task<bool> TryAcquireLeaseAsync(
        string lockKey,
        string token,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return multiplexer.GetDatabase().StringSetAsync(lockKey, token, leaseDuration, When.NotExists);
    }

    /// <inheritdoc />
    public async Task<bool> TrySetWithLeaseAsync(
        string lockKey,
        string token,
        string cacheKey,
        string payload,
        TimeSpan cacheTtl,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ttlMs = Math.Max(1L, (long)cacheTtl.TotalMilliseconds);
        var result = (int)await multiplexer.GetDatabase().ScriptEvaluateAsync(
            FencedSetLua,
            keys: [(RedisKey)lockKey, (RedisKey)cacheKey],
            values: [(RedisValue)token, (RedisValue)payload, (RedisValue)ttlMs]);
        return result == 1;
    }

    /// <inheritdoc />
    public async Task ReleaseLeaseAsync(
        string lockKey,
        string token,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = await multiplexer.GetDatabase().ScriptEvaluateAsync(
            FencedReleaseLua,
            keys: [(RedisKey)lockKey],
            values: [(RedisValue)token]);
    }
}
