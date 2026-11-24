namespace ProductsFlow.Catalog.OutboxWorker;

/// <summary>
/// Структурированное логирование <c>CatalogOutboxWorker</c> через <c>[LoggerMessage]</c> (без строк подключения и payload).
/// </summary>
internal static partial class CatalogOutboxWorkerLog
{
    [LoggerMessage(
        EventId = 6401,
        Level = LogLevel.Information,
        Message = "Catalog OutboxWorker connected to RabbitMQ with Publisher Confirms enabled.")]
    internal static partial void Connected(ILogger logger);

    [LoggerMessage(
        EventId = 6402,
        Level = LogLevel.Warning,
        Message = "Catalog OutboxWorker reconnect scheduled after {ErrorType}.")]
    internal static partial void ReconnectScheduled(ILogger logger, string errorType);
}
