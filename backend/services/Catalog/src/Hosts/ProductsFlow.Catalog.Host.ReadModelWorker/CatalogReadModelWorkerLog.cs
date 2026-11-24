using Microsoft.Extensions.Logging;

namespace ProductsFlow.Catalog.Host.ReadModelWorker;

/// <summary>
/// Структурированное логирование <c>CatalogReadModelWorker</c> через <c>[LoggerMessage]</c> (0 боксинга, без секретов).
/// </summary>
internal static partial class CatalogReadModelWorkerLog
{
    [LoggerMessage(
        EventId = 6201,
        Level = LogLevel.Information,
        Message = "Catalog ReadModelWorker subscribed to RabbitMQ queue {QueueName} (metrics port {MetricsPort}).")]
    internal static partial void Subscribed(ILogger logger, string queueName, int metricsPort);

    [LoggerMessage(
        EventId = 6202,
        Level = LogLevel.Warning,
        Message = "Catalog ReadModelWorker RabbitMQ channel closed unexpectedly; reconnecting.")]
    internal static partial void ChannelClosed(ILogger logger);

    [LoggerMessage(
        EventId = 6203,
        Level = LogLevel.Warning,
        Message = "Catalog ReadModelWorker connection loop failed with {ErrorType}; retrying after delay.")]
    internal static partial void ReconnectScheduled(ILogger logger, string errorType);
}
