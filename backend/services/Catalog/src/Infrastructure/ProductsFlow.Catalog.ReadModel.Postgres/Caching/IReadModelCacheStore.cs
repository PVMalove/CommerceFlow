using StackExchange.Redis;

namespace ProductsFlow.Catalog.ReadModel.Postgres.Caching;

/// <summary>
/// Узкая абстракция Redis-кэша и распределённой аренды с fencing-токеном для PostgreSQL Read-Model.
/// </summary>
public interface IReadModelCacheStore
{
    /// <summary>Читает сериализованное значение по ключу.</summary>
    /// <param name="key">Ключ кэша.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Строка JSON либо <c>null</c> при промахе.</returns>
    Task<string?> GetStringAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Пытается атомарно захватить аренду ключа (<c>SET NX PX</c>) с уникальным токеном.</summary>
    /// <param name="lockKey">Ключ аренды.</param>
    /// <param name="token">Уникальный fencing-токен.</param>
    /// <param name="leaseDuration">Длительность аренды.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если аренда получена.</returns>
    Task<bool> TryAcquireLeaseAsync(string lockKey, string token, TimeSpan leaseDuration, CancellationToken cancellationToken = default);

    /// <summary>Атомарно записывает значение кэша только при совпадении fencing-токена аренды.</summary>
    /// <param name="lockKey">Ключ аренды.</param>
    /// <param name="token">Уникальный fencing-токен.</param>
    /// <param name="cacheKey">Ключ кэша.</param>
    /// <param name="payload">JSON-снимок.</param>
    /// <param name="cacheTtl">Срок жизни записи.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если токен совпал и запись выполнена.</returns>
    Task<bool> TrySetWithLeaseAsync(string lockKey, string token, string cacheKey, string payload, TimeSpan cacheTtl, CancellationToken cancellationToken = default);

    /// <summary>Атомарно освобождает аренду только при совпадении fencing-токена.</summary>
    /// <param name="lockKey">Ключ аренды.</param>
    /// <param name="token">Уникальный fencing-токен.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Задача освобождения.</returns>
    Task ReleaseLeaseAsync(string lockKey, string token, CancellationToken cancellationToken = default);
}

/// <summary>
/// Реализация <see cref="IReadModelCacheStore"/> поверх <see cref="IConnectionMultiplexer"/>
/// с атомарными Lua-скриптами проверки fencing-токена.
/// </summary>
/// <param name="multiplexer">Единый Singleton мультиплексор Redis.</param>
public sealed class RedisReadModelCacheStore(IConnectionMultiplexer multiplexer) : IReadModelCacheStore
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
    public Task<bool> TryAcquireLeaseAsync(
        string lockKey, string token, TimeSpan leaseDuration, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return multiplexer.GetDatabase().StringSetAsync(lockKey, token, leaseDuration, When.NotExists);
    }

    /// <inheritdoc />
    public async Task<bool> TrySetWithLeaseAsync(
        string lockKey, string token, string cacheKey, string payload, TimeSpan cacheTtl, CancellationToken cancellationToken = default)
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
    public async Task ReleaseLeaseAsync(string lockKey, string token, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = await multiplexer.GetDatabase().ScriptEvaluateAsync(
            FencedReleaseLua,
            keys: [(RedisKey)lockKey],
            values: [(RedisValue)token]);
    }
}
