using Microsoft.Extensions.Logging;

namespace ProductsFlow.Catalog.Search;

/// <summary>
/// Высокопроизводительные структурные логи поискового адаптера через <see cref="LoggerMessageAttribute"/>.
/// </summary>
internal static partial class CatalogSearchLog
{
    [LoggerMessage(
        EventId = 4101,
        Level = LogLevel.Warning,
        Message = "Catalog search cache Redis GET failed (fail-open to OpenSearch)")]
    internal static partial void CacheReadFailed(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 4102,
        Level = LogLevel.Warning,
        Message = "Catalog search cache payload is corrupt (treating as cache miss)")]
    internal static partial void CachePayloadCorrupt(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 4103,
        Level = LogLevel.Warning,
        Message = "Catalog search cache Redis SET failed (serving uncached page)")]
    internal static partial void CacheWriteFailed(ILogger logger, Exception exception);
}
