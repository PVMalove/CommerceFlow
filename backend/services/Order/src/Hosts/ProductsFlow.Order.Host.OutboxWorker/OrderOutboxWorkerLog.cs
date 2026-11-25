using Microsoft.Extensions.Logging;

namespace ProductsFlow.Order.Host.OutboxWorker;

/// <summary>
/// Структурированное журналирование воркера публикации outbox Order в Kafka через <c>[LoggerMessage]</c>.
/// </summary>
internal static partial class OrderOutboxWorkerLog
{
    [LoggerMessage(
        EventId = 6201,
        Level = LogLevel.Warning,
        Message = "Order outbox relay cycle failed; retrying after {ReconnectDelaySeconds}s")]
    internal static partial void RelayCycleFailed(ILogger logger, Exception exception, int reconnectDelaySeconds);

    [LoggerMessage(
        EventId = 6202,
        Level = LogLevel.Debug,
        Message = "Order outbox batch completed: published={PublishedCount}, deferred={DeferredCount}")]
    internal static partial void BatchCompleted(ILogger logger, int publishedCount, int deferredCount);
}
