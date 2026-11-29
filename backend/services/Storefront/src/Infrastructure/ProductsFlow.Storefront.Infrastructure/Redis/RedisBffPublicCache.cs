using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using ProductsFlow.Storefront.Application.Abstractions;
using StackExchange.Redis;

namespace ProductsFlow.Storefront.Infrastructure.Redis;

/// <summary>
/// Публичный кэш витрины и первой страницы поиска поверх Redis с Single-Flight дедупликацией
/// и строгим fail-open режимом (сбой Redis никогда не прерывает выдачу витрины).
/// </summary>
public sealed class RedisBffPublicCache(
    IConnectionMultiplexer redis,
    ILogger<RedisBffPublicCache> logger)
    : IBffPublicCache
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string, Lazy<Task<object?>>> inflight = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public async Task<BffOutcome<T>> GetOrCreateAsync<T>(
        string cacheKey,
        Func<CancellationToken, Task<(BffOutcome<T> Outcome, TimeSpan? Ttl)>> factory,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheKey);
        ArgumentNullException.ThrowIfNull(factory);

        var cached = await TryReadAsync<T>(cacheKey);
        if (cached.Found)
        {
            return BffOutcome<T>.Success(cached.Value!);
        }

        var lazy = inflight.GetOrAdd(
            cacheKey,
            _ => new Lazy<Task<object?>>(
                async () =>
                {
                    var (outcome, ttl) = await factory(cancellationToken);
                    if (outcome.IsSuccess && ttl is { } validTtl && validTtl > TimeSpan.Zero)
                    {
                        await TryWriteAsync(cacheKey, outcome.Value!, validTtl);
                    }

                    return outcome;
                },
                LazyThreadSafetyMode.ExecutionAndPublication));

        try
        {
            var result = await lazy.Value;
            return (BffOutcome<T>)result!;
        }
        finally
        {
            inflight.TryRemove(new KeyValuePair<string, Lazy<Task<object?>>>(cacheKey, lazy));
        }
    }

    private async Task<(bool Found, T? Value)> TryReadAsync<T>(string cacheKey)
    {
        try
        {
            if (!redis.IsConnected)
            {
                return (false, default);
            }

            var raw = await redis.GetDatabase().StringGetAsync(cacheKey);
            if (!raw.HasValue)
            {
                return (false, default);
            }

            var value = JsonSerializer.Deserialize<T>(raw.ToString(), JsonOptions);
            return value is not null ? (true, value) : (false, default);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or JsonException)
        {
            logger.LogDebug(ex, "Fail-open public cache read miss for key {CacheKey}.", cacheKey);
            return (false, default);
        }
    }

    private async Task TryWriteAsync<T>(string cacheKey, T value, TimeSpan ttl)
    {
        try
        {
            if (!redis.IsConnected)
            {
                return;
            }

            var json = JsonSerializer.Serialize(value, JsonOptions);
            await redis.GetDatabase().StringSetAsync(cacheKey, json, ttl);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogDebug(ex, "Fail-open public cache write skipped for key {CacheKey}.", cacheKey);
        }
    }
}
