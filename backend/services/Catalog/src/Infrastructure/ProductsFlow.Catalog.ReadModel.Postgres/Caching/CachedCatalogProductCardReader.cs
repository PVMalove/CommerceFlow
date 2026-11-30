using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Application.ReadModels;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Pagination;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.ReadModel.Postgres.Caching;

/// <summary>
/// Singleton-координатор локального Single-Flight и выделенного бюджета конкурентных загрузок PostgreSQL Read-Model.
/// </summary>
public sealed class ReadModelSingleFlightCoordinator : IDisposable
{
    private readonly ConcurrentDictionary<string, Lazy<Task<object?>>> inFlight = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim postgresBudget;

    /// <summary>
    /// Создаёт координатор с бюджетом конкурентных обращений к PostgreSQL Read-Model.
    /// </summary>
    /// <param name="maxConcurrentLoads">Максимальное число одновременных загрузок из PostgreSQL.</param>
    public ReadModelSingleFlightCoordinator(int maxConcurrentLoads = 64)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrentLoads, 1);
        this.postgresBudget = new SemaphoreSlim(maxConcurrentLoads, maxConcurrentLoads);
    }

    /// <summary>
    /// Схлопывает конкурентные промахи по ключу внутри одной реплики; отмена одного вызывающего
    /// снимает только его ожидание и не прерывает работу лидера.
    /// </summary>
    /// <typeparam name="T">Тип загружаемого значения.</typeparam>
    /// <param name="key">Канонический ключ кэша.</param>
    /// <param name="factory">Фабрика загрузки значения.</param>
    /// <param name="cancellationToken">Токен отмены ожидания вызывающего.</param>
    /// <returns>Загруженное значение.</returns>
    public async Task<T> RunAsync<T>(string key, Func<Task<T>> factory, CancellationToken cancellationToken)
    {
        var lazy = this.inFlight.GetOrAdd(
            key,
            _ => new Lazy<Task<object?>>(async () => await factory(), LazyThreadSafetyMode.ExecutionAndPublication));

        var task = lazy.Value;
        _ = task.ContinueWith(
            static (_, state) =>
            {
                var (dict, k, entry) = ((ConcurrentDictionary<string, Lazy<Task<object?>>>, string, Lazy<Task<object?>>))state!;
                dict.TryRemove(new KeyValuePair<string, Lazy<Task<object?>>>(k, entry));
            },
            (this.inFlight, key, lazy),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        var result = await task.WaitAsync(cancellationToken);
        return (T)result!;
    }

    /// <summary>
    /// Выполняет загрузку из PostgreSQL в пределах выделенного бюджета конкурентности;
    /// при исчерпании бюджета бросает <see cref="CatalogCapacityExceededException"/> (<c>503</c>).
    /// </summary>
    /// <typeparam name="T">Тип результата.</typeparam>
    /// <param name="action">Операция чтения PostgreSQL.</param>
    /// <param name="waitTimeout">Предельное время ожидания слота.</param>
    /// <param name="cancellationToken">Токен отмены ожидания.</param>
    /// <returns>Результат чтения источника.</returns>
    public async Task<T> ExecuteWithinBudgetAsync<T>(
        Func<CancellationToken, Task<T>> action,
        TimeSpan waitTimeout,
        CancellationToken cancellationToken)
    {
        if (!await this.postgresBudget.WaitAsync(waitTimeout, cancellationToken))
        {
            throw new CatalogCapacityExceededException("postgres_readmodel");
        }

        try
        {
            return await action(cancellationToken);
        }
        finally
        {
            this.postgresBudget.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        this.postgresBudget.Dispose();
    }
}

/// <summary>
/// Декоратор над <see cref="ICatalogProductCardReader"/>, кэширующий ТОЛЬКО публичные активные карточки
/// (<c>Status == Active &amp;&amp; OwnerIsActive</c>) и первую страницу списка (<c>AfterCursor is null</c>) в Redis
/// с межрепличной арендой (fencing token), джиттером TTL и отдельным бюджетом загрузок PostgreSQL.
/// </summary>
public sealed class CachedCatalogProductCardReader(
    ICatalogProductCardReader inner,
    IReadModelCacheStore cacheStore,
    ReadModelSingleFlightCoordinator singleFlight,
    IOptionsMonitor<CatalogReadModelCacheOptions> optionsMonitor,
    CatalogReadModelMetrics metrics,
    ILogger<CachedCatalogProductCardReader> logger) : ICatalogProductCardReader
{
    /// <inheritdoc />
    public Task<CatalogProductCardRecord?> GetByIdAsync(
        ProductId productId,
        CancellationToken cancellationToken = default) =>
        GetByIdCachedCoreAsync(null, productId, cancellationToken);

    /// <inheritdoc />
    public Task<CatalogProductCardRecord?> GetByIdInTenantAsync(
        Guid tenantId,
        ProductId productId,
        CancellationToken cancellationToken) =>
        GetByIdCachedCoreAsync(tenantId, productId, cancellationToken);

    /// <inheritdoc />
    public async Task<Page<CatalogProductCardRecord>> ListAsync(
        ProductCardListCriteria criteria,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(criteria);

        var options = optionsMonitor.CurrentValue;
        if (!options.Enabled || criteria.AfterCursor is not null)
        {
            if (options.Enabled)
            {
                metrics.RecordCache("list", "bypass");
            }

            return await inner.ListAsync(criteria, cancellationToken);
        }

        var key = ReadModelCacheKeyBuilder.BuildFirstPageListKey(criteria, options.ViewVersion);
        return await GetOrLoadAsync(
            entity: "list",
            key: key,
            baseTtlSeconds: options.FirstPageListTtlSeconds,
            options: options,
            deserialize: TryDeserializeList,
            serialize: SerializeList,
            canCache: static _ => true,
            loadSource: ct => inner.ListAsync(criteria, ct),
            cancellationToken: cancellationToken);
    }

    private async Task<CatalogProductCardRecord?> GetByIdCachedCoreAsync(
        Guid? tenantId,
        ProductId productId,
        CancellationToken cancellationToken)
    {
        var options = optionsMonitor.CurrentValue;
        if (!options.Enabled || productId.IsEmpty)
        {
            return tenantId.HasValue
                ? await inner.GetByIdInTenantAsync(tenantId.Value, productId, cancellationToken)
                : await inner.GetByIdAsync(productId, cancellationToken);
        }

        var key = ReadModelCacheKeyBuilder.BuildCardKey(tenantId, productId.Value, options.ViewVersion);
        return await GetOrLoadAsync(
            entity: "card",
            key: key,
            baseTtlSeconds: options.CardTtlSeconds,
            options: options,
            deserialize: TryDeserializeCard,
            serialize: SerializeCard,
            // Наполняем кэш ТОЛЬКО публичными активными карточками активных владельцев.
            canCache: static card => card is { Status: ProductStatus.Active, OwnerIsActive: true },
            loadSource: ct => tenantId.HasValue
                ? inner.GetByIdInTenantAsync(tenantId.Value, productId, ct)
                : inner.GetByIdAsync(productId, ct),
            cancellationToken: cancellationToken);
    }

    private async Task<T> GetOrLoadAsync<T>(
        string entity,
        string key,
        int baseTtlSeconds,
        CatalogReadModelCacheOptions options,
        Func<string, (bool Ok, T Value)> deserialize,
        Func<T, string> serialize,
        Func<T, bool> canCache,
        Func<CancellationToken, Task<T>> loadSource,
        CancellationToken cancellationToken)
    {
        var (hit, cachedValue, available) = await TryReadAsync(entity, key, deserialize, cancellationToken);
        if (hit)
        {
            metrics.RecordCache(entity, "hit");
            return cachedValue!;
        }

        if (!available)
        {
            return await LoadWithinBudgetAsync(entity, loadSource, options, cancellationToken);
        }

        return await singleFlight.RunAsync(
            key,
            () => CoordinateDistributedFillAsync(entity, key, baseTtlSeconds, options, deserialize, serialize, canCache, loadSource),
            cancellationToken);
    }

    private async Task<T> CoordinateDistributedFillAsync<T>(
        string entity,
        string key,
        int baseTtlSeconds,
        CatalogReadModelCacheOptions options,
        Func<string, (bool Ok, T Value)> deserialize,
        Func<T, string> serialize,
        Func<T, bool> canCache,
        Func<CancellationToken, Task<T>> loadSource)
    {
        var lockKey = string.Concat(key, ":lock");
        var token = Guid.NewGuid().ToString("N");
        var leaseDuration = TimeSpan.FromMilliseconds(options.LeaseDurationMs);

        bool acquired;
        try
        {
            acquired = await cacheStore.TryAcquireLeaseAsync(lockKey, token, leaseDuration, CancellationToken.None);
        }
        catch (Exception exception)
        {
            metrics.RecordCache(entity, "error");
            logger.LogWarning(exception, "Catalog Read-Model cache lease acquisition failed; falling back under PostgreSQL budget.");
            metrics.RecordCache(entity, "miss");
            return await LoadWithinBudgetAsync(entity, loadSource, options, CancellationToken.None);
        }

        if (acquired)
        {
            return await PopulateAsWinnerAsync(entity, lockKey, token, key, baseTtlSeconds, options, deserialize, serialize, canCache, loadSource);
        }

        var deadline = Stopwatch.GetTimestamp() + (long)(options.FollowerWaitDeadlineMs * (Stopwatch.Frequency / 1000.0));
        while (Stopwatch.GetTimestamp() < deadline)
        {
            var jitterMs = Random.Shared.Next(0, Math.Max(1, options.FollowerPollIntervalMs / 2) + 1);
            await Task.Delay(options.FollowerPollIntervalMs + jitterMs, CancellationToken.None);

            var (hit, awaitedValue, available) = await TryReadAsync(entity, key, deserialize, CancellationToken.None);
            if (hit)
            {
                metrics.RecordCache(entity, "coalesced");
                return awaitedValue!;
            }

            if (!available)
            {
                break;
            }

            try
            {
                if (await cacheStore.TryAcquireLeaseAsync(lockKey, token, leaseDuration, CancellationToken.None))
                {
                    return await PopulateAsWinnerAsync(entity, lockKey, token, key, baseTtlSeconds, options, deserialize, serialize, canCache, loadSource);
                }
            }
            catch (Exception exception)
            {
                metrics.RecordCache(entity, "error");
                logger.LogWarning(exception, "Catalog Read-Model follower lease re-check failed.");
                break;
            }
        }

        metrics.RecordCache(entity, "miss");
        return await LoadWithinBudgetAsync(entity, loadSource, options, CancellationToken.None);
    }

    private async Task<T> PopulateAsWinnerAsync<T>(
        string entity,
        string lockKey,
        string token,
        string key,
        int baseTtlSeconds,
        CatalogReadModelCacheOptions options,
        Func<string, (bool Ok, T Value)> deserialize,
        Func<T, string> serialize,
        Func<T, bool> canCache,
        Func<CancellationToken, Task<T>> loadSource)
    {
        try
        {
            var (doubleHit, doubleValue, _) = await TryReadAsync(entity, key, deserialize, CancellationToken.None);
            if (doubleHit)
            {
                metrics.RecordCache(entity, "hit");
                return doubleValue!;
            }

            metrics.RecordCache(entity, "miss");
            var loaded = await LoadWithinBudgetAsync(entity, loadSource, options, CancellationToken.None);
            if (canCache(loaded))
            {
                var payload = serialize(loaded);
                if (Encoding.UTF8.GetByteCount(payload) <= options.MaxCacheEntryBytes)
                {
                    try
                    {
                        var ttl = options.ComputeEffectiveTtl(baseTtlSeconds);
                        _ = await cacheStore.TrySetWithLeaseAsync(lockKey, token, key, payload, ttl, CancellationToken.None);
                    }
                    catch (Exception exception)
                    {
                        metrics.RecordCache(entity, "error");
                        logger.LogWarning(exception, "Catalog Read-Model cache write failed.");
                    }
                }
            }

            return loaded;
        }
        finally
        {
            try
            {
                await cacheStore.ReleaseLeaseAsync(lockKey, token, CancellationToken.None);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Catalog Read-Model cache lease release failed.");
            }
        }
    }

    private async Task<T> LoadWithinBudgetAsync<T>(
        string entity,
        Func<CancellationToken, Task<T>> loadSource,
        CatalogReadModelCacheOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            return await singleFlight.ExecuteWithinBudgetAsync(
                async ct =>
                {
                    using var sourceTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    sourceTimeout.CancelAfter(TimeSpan.FromSeconds(options.SourceLoadTimeoutSeconds));
                    return await loadSource(sourceTimeout.Token);
                },
                TimeSpan.FromMilliseconds(options.ConcurrencyWaitTimeoutMs),
                cancellationToken);
        }
        catch (CatalogCapacityExceededException)
        {
            metrics.RecordCache(entity, "rejected");
            throw;
        }
    }

    private async Task<(bool Hit, T? Value, bool Available)> TryReadAsync<T>(
        string entity,
        string key,
        Func<string, (bool Ok, T Value)> deserialize,
        CancellationToken cancellationToken)
    {
        string? raw;
        try
        {
            raw = await cacheStore.GetStringAsync(key, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            metrics.RecordCache(entity, "error");
            logger.LogWarning(exception, "Catalog Read-Model cache read failed; falling back under PostgreSQL budget.");
            return (false, default, false);
        }

        if (raw is null)
        {
            return (false, default, true);
        }

        try
        {
            var (ok, value) = deserialize(raw);
            if (!ok)
            {
                return (false, default, true);
            }

            return (true, value, true);
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            metrics.RecordCache(entity, "error");
            logger.LogWarning(exception, "Catalog Read-Model cache payload is corrupt.");
            return (false, default, true);
        }
    }

    private static string SerializeCard(CatalogProductCardRecord? card) =>
        JsonSerializer.Serialize(CachedCardDto.FromRecord(card!), CatalogReadModelCacheJsonContext.Default.CachedCardDto);

    private static (bool Ok, CatalogProductCardRecord? Value) TryDeserializeCard(string raw)
    {
        var dto = JsonSerializer.Deserialize(raw, CatalogReadModelCacheJsonContext.Default.CachedCardDto);
        return dto is null ? (false, null) : (true, dto.ToRecord());
    }

    private static string SerializeList(Page<CatalogProductCardRecord> page)
    {
        var items = new CachedCardDto[page.Items.Count];
        for (var i = 0; i < page.Items.Count; i++)
        {
            items[i] = CachedCardDto.FromRecord(page.Items[i]);
        }

        var dto = new CachedCardPageDto(items, page.PageInfo.NextCursor, page.PageInfo.HasMore);
        return JsonSerializer.Serialize(dto, CatalogReadModelCacheJsonContext.Default.CachedCardPageDto);
    }

    private static (bool Ok, Page<CatalogProductCardRecord> Value) TryDeserializeList(string raw)
    {
        var dto = JsonSerializer.Deserialize(raw, CatalogReadModelCacheJsonContext.Default.CachedCardPageDto);
        if (dto is null)
        {
            return (false, new Page<CatalogProductCardRecord>(Array.Empty<CatalogProductCardRecord>(), new PageInfo(null, null, false, false)));
        }

        var items = new CatalogProductCardRecord[dto.Items.Count];
        for (var i = 0; i < dto.Items.Count; i++)
        {
            items[i] = dto.Items[i].ToRecord();
        }

        return (true, new Page<CatalogProductCardRecord>(items, new PageInfo(dto.NextCursor, null, dto.HasMore, false)));
    }
}

internal sealed record CachedCardDto(
    Guid ProductId,
    string Name,
    string Description,
    decimal Price,
    string Category,
    int Status,
    DateTimeOffset CreatedAtUtc,
    string? ImageS3Key,
    DateTimeOffset? ImageUpdatedAtUtc,
    Guid OwnerId,
    string OwnerRole,
    bool OwnerIsActive,
    int AvailableStock,
    int ReservedStock,
    long TotalSoldCount,
    DateTimeOffset? LastSoldAtUtc,
    int CatalogSearchRevision,
    long OwnerProjectionVersion,
    long InventoryProjectionVersion,
    long OrderProjectionVersion)
{
    internal static CachedCardDto FromRecord(CatalogProductCardRecord r) =>
        new(
            r.ProductId, r.Name, r.Description, r.Price, r.Category, (int)r.Status,
            r.CreatedAtUtc, r.ImageS3Key, r.ImageUpdatedAtUtc, r.OwnerId, r.OwnerRole,
            r.OwnerIsActive, r.AvailableStock, r.ReservedStock, r.TotalSoldCount,
            r.LastSoldAtUtc, r.CatalogSearchRevision, r.OwnerProjectionVersion,
            r.InventoryProjectionVersion, r.OrderProjectionVersion);

    internal CatalogProductCardRecord ToRecord() =>
        new(
            ProductId, Name, Description, Price, Category, (ProductStatus)Status,
            CreatedAtUtc, ImageS3Key, ImageUpdatedAtUtc, OwnerId, OwnerRole,
            OwnerIsActive, AvailableStock, ReservedStock, TotalSoldCount,
            LastSoldAtUtc, CatalogSearchRevision, OwnerProjectionVersion,
            InventoryProjectionVersion, OrderProjectionVersion);
}

internal sealed record CachedCardPageDto(IReadOnlyList<CachedCardDto> Items, string? NextCursor, bool HasMore);

[JsonSerializable(typeof(CachedCardDto))]
[JsonSerializable(typeof(CachedCardPageDto))]
internal sealed partial class CatalogReadModelCacheJsonContext : JsonSerializerContext;
