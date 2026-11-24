using Microsoft.Extensions.Logging;

namespace ProductsFlow.Catalog.Host.SearchWorker;

/// <summary>
/// Структурированное логирование <c>CatalogSearchWorker</c> через <c>[LoggerMessage]</c> (без секретов и тел событий).
/// </summary>
internal static partial class CatalogSearchWorkerLog
{
    [LoggerMessage(
        EventId = 6101,
        Level = LogLevel.Information,
        Message = "Catalog SearchWorker subscribed to RabbitMQ queue {QueueName} (metrics port {MetricsPort}).")]
    internal static partial void Subscribed(ILogger logger, string queueName, int metricsPort);

    [LoggerMessage(
        EventId = 6102,
        Level = LogLevel.Warning,
        Message = "Catalog SearchWorker RabbitMQ channel closed unexpectedly; reconnecting.")]
    internal static partial void ChannelClosed(ILogger logger);

    [LoggerMessage(
        EventId = 6103,
        Level = LogLevel.Warning,
        Message = "Catalog SearchWorker connection loop failed with {ErrorType}; retrying after delay.")]
    internal static partial void ReconnectScheduled(ILogger logger, string errorType);
}
