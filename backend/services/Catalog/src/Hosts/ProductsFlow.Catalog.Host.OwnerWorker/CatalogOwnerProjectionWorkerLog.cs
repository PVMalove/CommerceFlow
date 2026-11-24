namespace ProductsFlow.Catalog.Worker;

/// <summary>
/// Структурированное логирование <c>CatalogOwnerProjectionWorker</c> через <c>[LoggerMessage]</c> (без секретов и тел событий).
/// </summary>
internal static partial class CatalogOwnerProjectionWorkerLog
{
    [LoggerMessage(
        EventId = 6301,
        Level = LogLevel.Information,
        Message = "Catalog OwnerWorker subscribed to Identity queue {QueueName}.")]
    internal static partial void Subscribed(ILogger logger, string queueName);

    [LoggerMessage(
        EventId = 6302,
        Level = LogLevel.Warning,
        Message = "Catalog OwnerWorker RabbitMQ channel closed unexpectedly; subscription will reconnect.")]
    internal static partial void ChannelClosed(ILogger logger);

    [LoggerMessage(
        EventId = 6303,
        Level = LogLevel.Warning,
        Message = "Catalog OwnerWorker reconnect scheduled after {ErrorType}.")]
    internal static partial void ReconnectScheduled(ILogger logger, string errorType);

    [LoggerMessage(
        EventId = 6304,
        Level = LogLevel.Warning,
        Message = "Identity event rejected by owner projection handler with code {ErrorCode}.")]
    internal static partial void EventRejected(ILogger logger, string errorCode);
}
