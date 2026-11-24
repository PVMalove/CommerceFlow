using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Search;
using ProductsFlow.Kernel.Domain.Pagination;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Search;

/// <summary>
/// Scrutor-декоратор над <see cref="IProductSearchReader"/>, кэширующий ТОЛЬКО первую страницу поиска
/// (<c>Cursor is null</c>) в Redis с TTL 60с, защитой от Cache Stampede (<see cref="SearchSingleFlightCoordinator"/>),
/// Source-Gen JSON-сериализацией и строгим режимом <b>fail-open</b> при недоступности Redis.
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

        var key = SearchCacheKeyBuilder.Build(criteria);
        var cached = await TryReadCacheAsync(key, cancellationToken);
        if (cached is not null)
        {
            metrics.RecordCache("hit");
            return cached;
        }

        // Single-Flight Guard через Singleton-координатор: при промахе 100 конкурентных клиентов
        // по одному горячему ключу в OpenSearch уходит только 1 запрос.
        return await singleFlight.RunAsync(
            key,
            () => LoadAndPopulateCacheAsync(key, criteria),
            cancellationToken);
    }

    private async Task<Page<ProductView>> LoadAndPopulateCacheAsync(string key, ProductSearchCriteria criteria)
    {
        metrics.RecordCache("miss");
        var page = await inner.SearchAsync(criteria, CancellationToken.None);
        await TryWriteCacheAsync(key, page, CancellationToken.None);
        return page;
    }

    private async Task<Page<ProductView>?> TryReadCacheAsync(string key, CancellationToken cancellationToken)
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
            return null;
        }

        if (raw is null)
        {
            return null;
        }

        try
        {
            var dto = JsonSerializer.Deserialize(raw, CatalogSearchJsonContext.Default.CachedSearchPageDto);
            if (dto is null)
            {
                return null;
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

            return new Page<ProductView>(items, new PageInfo(dto.NextCursor, null, dto.HasMore, false));
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            metrics.RecordCache("error");
            CatalogSearchLog.CachePayloadCorrupt(logger, exception);
            return null;
        }
    }

    private async Task TryWriteCacheAsync(string key, Page<ProductView> page, CancellationToken cancellationToken)
    {
        try
        {
            var ttlSeconds = optionsMonitor.CurrentValue.FirstPageCacheTtlSeconds;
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
            await cacheStore.SetStringAsync(key, payload, TimeSpan.FromSeconds(ttlSeconds), cancellationToken);
        }
        catch (Exception exception)
        {
            metrics.RecordCache("error");
            CatalogSearchLog.CacheWriteFailed(logger, exception);
        }
    }
}
