using Microsoft.Extensions.Logging;

namespace ProductsFlow.Order.Host.SagaWorker;

/// <summary>
/// Структурированное журналирование воркера оркестрации саги и Kafka-консьюмера через <c>[LoggerMessage]</c>.
/// </summary>
internal static partial class OrderSagaWorkerLog
{
    [LoggerMessage(
        EventId = 6301,
        Level = LogLevel.Information,
        Message = "Order Kafka saga reply consumer subscribed to {Topic} (group={ConsumerGroup})")]
    internal static partial void KafkaConsumerSubscribed(ILogger logger, string topic, string consumerGroup);

    [LoggerMessage(
        EventId = 6302,
        Level = LogLevel.Warning,
        Message = "Order Kafka saga reply consumer ignored unknown event type {EventType} ({EventId})")]
    internal static partial void UnknownReplyEventType(ILogger logger, string eventType, Guid eventId);

    [LoggerMessage(
        EventId = 6303,
        Level = LogLevel.Warning,
        Message = "Order Kafka saga reply command {EventType} for order {OrderId} returned domain failure {ErrorCode}")]
    internal static partial void ReplyCommandFailed(ILogger logger, string eventType, Guid orderId, string errorCode);

    [LoggerMessage(
        EventId = 6304,
        Level = LogLevel.Warning,
        Message = "Order Kafka saga reply consume loop encountered error; retrying after 2s")]
    internal static partial void ConsumeLoopError(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 6305,
        Level = LogLevel.Information,
        Message = "Order Kafka saga reply consumer closed cleanly during graceful shutdown")]
    internal static partial void KafkaConsumerClosed(ILogger logger);
}
