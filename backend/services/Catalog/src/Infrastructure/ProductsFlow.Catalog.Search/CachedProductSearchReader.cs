using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Search;
using ProductsFlow.Kernel.Domain.Pagination;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Search;

/// <summary>
/// Scrutor-декоратор над <see cref="IProductSearchReader"/>, кэширующий ТОЛЬКО первую страницу поиска
/// (<c>Cursor is null</c>) в Redis с локальным Single-Flight, межрепличной арендой с fencing-токеном,
/// джиттером TTL в пределах бюджета видимости, ограничением размера записи и выделенным бюджетом конкурентных загрузок OpenSearch.
/// </summary>
public sealed class CachedProductSearchReader(
    IProductSearchReader inner,
    ISearchCacheStore cacheStore,
    SearchSingleFlightCoordinator singleFlight,
    IOptionsMonitor<CatalogSearchOptions> optionsMonitor,
    CatalogSearchMetrics metrics,
    ILogger<CachedProductSearchReader> logger) : IProductSearchReader
{
    /// <inheritdoc />
    public async Task<Page<ProductView>> SearchAsync(
        ProductSearchCriteria criteria,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(criteria);

        // Контракт issue #293: кэшируется только первая страница (без курсора).
        if (criteria.Cursor is not null)
        {
            metrics.RecordCache("bypass");
            return await inner.SearchAsync(criteria, cancellationToken);
        }

        var options = optionsMonitor.CurrentValue;
        var key = SearchCacheKeyBuilder.Build(criteria, options.CacheViewVersion);
        var (cached, cacheAvailable) = await TryReadCacheAsync(key, cancellationToken);
        if (cached is not null)
        {
            metrics.RecordCache("hit");
            return cached;
        }

        // Отказ Redis: загружаем OpenSearch в пределах выделенного бюджета конкурентности (управляемый 503 при исчерпании).
        if (!cacheAvailable)
        {
            return await LoadWithinBudgetAsync(criteria, options, cancellationToken);
        }

        // Локальный Single-Flight внутри реплики + межрепличная аренда с fencing-токеном в Redis.
        return await singleFlight.RunAsync(
            key,
            () => CoordinateDistributedFillAsync(key, criteria, options),
            cancellationToken);
    }

    private async Task<Page<ProductView>> CoordinateDistributedFillAsync(
        string key,
        ProductSearchCriteria criteria,
        CatalogSearchOptions options)
    {
        if (!options.EnableDistributedLease)
        {
            metrics.RecordCache("miss");
            var page = await LoadWithinBudgetAsync(criteria, options, CancellationToken.None);
            await TryWriteCacheDirectAsync(key, page, options);
            return page;
        }

        var lockKey = string.Concat(key, ":lock");
        var leaseToken = Guid.NewGuid().ToString("N");
        var leaseDuration = TimeSpan.FromMilliseconds(options.LeaseDurationMs);

        bool leaseAcquired;
        try
        {
            leaseAcquired = await cacheStore.TryAcquireLeaseAsync(lockKey, leaseToken, leaseDuration, CancellationToken.None);
        }
        catch (Exception exception)
        {
            metrics.RecordCache("error");
            CatalogSearchLog.CacheWriteFailed(logger, exception);
            metrics.RecordCache("miss");
            return await LoadWithinBudgetAsync(criteria, options, CancellationToken.None);
        }

        if (leaseAcquired)
        {
            return await PopulateAsLeaseWinnerAsync(lockKey, leaseToken, key, criteria, options);
        }

        // Ведомая реплика ждёт наполнения кэша лидером с джиттером до своего дедлайна.
        var deadline = Stopwatch.GetTimestamp() + (long)(options.FollowerWaitDeadlineMs * (Stopwatch.Frequency / 1000.0));
        while (Stopwatch.GetTimestamp() < deadline)
        {
            var jitterMs = Random.Shared.Next(0, Math.Max(1, options.FollowerPollIntervalMs / 2) + 1);
            await Task.Delay(options.FollowerPollIntervalMs + jitterMs, CancellationToken.None);

            var (awaited, available) = await TryReadCacheAsync(key, CancellationToken.None);
            if (awaited is not null)
            {
                metrics.RecordCache("hit");
                return awaited;
            }

            if (!available)
            {
                break;
            }

            // Если аренда лидера истекла или освобождена — пробуем перехватить лидерство.
            try
            {
                if (await cacheStore.TryAcquireLeaseAsync(lockKey, leaseToken, leaseDuration, CancellationToken.None))
                {
                    return await PopulateAsLeaseWinnerAsync(lockKey, leaseToken, key, criteria, options);
                }
            }
            catch (Exception exception)
            {
                metrics.RecordCache("error");
                CatalogSearchLog.CacheWriteFailed(logger, exception);
                break;
            }
        }

        // Дедлайн ожидания исчерпан либо Redis деградировал — контролируемый fallback под бюджетом конкурентности.
        metrics.RecordCache("miss");
        return await LoadWithinBudgetAsync(criteria, options, CancellationToken.None);
    }

    private async Task<Page<ProductView>> PopulateAsLeaseWinnerAsync(
        string lockKey,
        string leaseToken,
        string key,
        ProductSearchCriteria criteria,
        CatalogSearchOptions options)
    {
        try
        {
            // Повторное чтение кэша после получения аренды (double-checked locking).
            var (doubleChecked, _) = await TryReadCacheAsync(key, CancellationToken.None);
            if (doubleChecked is not null)
            {
                metrics.RecordCache("hit");
                return doubleChecked;
            }

            metrics.RecordCache("miss");
            var page = await LoadWithinBudgetAsync(criteria, options, CancellationToken.None);
            await TryWriteCacheWithLeaseAsync(lockKey, leaseToken, key, page, options);
            return page;
        }
        finally
        {
            try
            {
                await cacheStore.ReleaseLeaseAsync(lockKey, leaseToken, CancellationToken.None);
            }
            catch (Exception exception)
            {
                CatalogSearchLog.CacheWriteFailed(logger, exception);
            }
        }
    }

    private async Task<Page<ProductView>> LoadWithinBudgetAsync(
        ProductSearchCriteria criteria,
        CatalogSearchOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            return await singleFlight.ExecuteWithinBudgetAsync(
                async ct =>
                {
                    using var sourceTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    sourceTimeout.CancelAfter(TimeSpan.FromSeconds(options.RequestTimeoutSeconds));
                    return await inner.SearchAsync(criteria, sourceTimeout.Token);
                },
                TimeSpan.FromMilliseconds(options.ConcurrencyWaitTimeoutMs),
                cancellationToken);
        }
        catch (CatalogCapacityExceededException)
        {
            metrics.RecordCache("rejected");
            throw;
        }
    }

    private async Task<(Page<ProductView>? Page, bool CacheAvailable)> TryReadCacheAsync(
        string key,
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
            metrics.RecordCache("error");
            CatalogSearchLog.CacheReadFailed(logger, exception);
            return (null, false);
        }

        if (raw is null)
        {
            return (null, true);
        }

        try
        {
            var dto = JsonSerializer.Deserialize(raw, CatalogSearchJsonContext.Default.CachedSearchPageDto);
            if (dto is null)
            {
                return (null, true);
            }

            var items = new ProductView[dto.Items.Count];
            for (var index = 0; index < dto.Items.Count; index++)
            {
                var item = dto.Items[index];
                items[index] = new ProductView(
                    item.Id,
                    item.Name,
                    item.Description,
                    item.Price,
                    item.Category,
                    item.UserId,
                    item.IsActive);
            }

            return (new Page<ProductView>(items, new PageInfo(dto.NextCursor, null, dto.HasMore, false)), true);
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            metrics.RecordCache("error");
            CatalogSearchLog.CachePayloadCorrupt(logger, exception);
            return (null, true);
        }
    }

    private async Task TryWriteCacheWithLeaseAsync(
        string lockKey,
        string leaseToken,
        string key,
        Page<ProductView> page,
        CatalogSearchOptions options)
    {
        var payload = SerializeIfWithinLimit(page, options);
        if (payload is null)
        {
            return;
        }

        try
        {
            var ttl = options.ComputeEffectiveTtl();
            _ = await cacheStore.TrySetWithLeaseAsync(lockKey, leaseToken, key, payload, ttl, CancellationToken.None);
        }
        catch (Exception exception)
        {
            metrics.RecordCache("error");
            CatalogSearchLog.CacheWriteFailed(logger, exception);
        }
    }

    private async Task TryWriteCacheDirectAsync(
        string key,
        Page<ProductView> page,
        CatalogSearchOptions options)
    {
        var payload = SerializeIfWithinLimit(page, options);
        if (payload is null)
        {
            return;
        }

        try
        {
            var ttl = options.ComputeEffectiveTtl();
            await cacheStore.SetStringAsync(key, payload, ttl, CancellationToken.None);
        }
        catch (Exception exception)
        {
            metrics.RecordCache("error");
            CatalogSearchLog.CacheWriteFailed(logger, exception);
        }
    }

    private static string? SerializeIfWithinLimit(Page<ProductView> page, CatalogSearchOptions options)
    {
        var items = new CachedSearchItemDto[page.Items.Count];
        for (var index = 0; index < page.Items.Count; index++)
        {
            var item = page.Items[index];
            items[index] = new CachedSearchItemDto(
                item.Id,
                item.Name,
                item.Description,
                item.Price,
                item.Category,
                item.UserId,
                item.IsActive);
        }

        var dto = new CachedSearchPageDto(items, page.PageInfo.NextCursor, page.PageInfo.HasMore);
        var payload = JsonSerializer.Serialize(dto, CatalogSearchJsonContext.Default.CachedSearchPageDto);
        return Encoding.UTF8.GetByteCount(payload) <= options.MaxCacheEntryBytes ? payload : null;
    }
}
