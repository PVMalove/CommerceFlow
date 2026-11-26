using Confluent.Kafka;
using ProductsFlow.Messaging.Kafka.Serialization;

namespace ProductsFlow.Inventory.Messaging.Kafka;

/// <summary>
/// Обработчик декодированного входящего события из топика Apache Kafka (<c>productsflow.inventory.events.v1</c>).
/// </summary>
public interface IInventoryKafkaEventHandler
{
    /// <summary>
    /// Применяет декодированный конверт события Inventory (например, обновляет документную проекцию MongoDB).
    /// </summary>
    /// <param name="envelope">Декодированный платформенный конверт Kafka.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task HandleAsync(KafkaEnvelope envelope, CancellationToken cancellationToken = default);
}

/// <summary>
/// Процессор входящих сообщений Apache Kafka для <c>Host.ReadModelWorker</c>:
/// декодирует через платформенный <see cref="KafkaMessageCodec"/> и изолирует poison-pill в <c>.dlq.v1</c>
/// до ручной фиксации offset без блокировки партиции.
/// </summary>
/// <param name="producer">Продюсер для перенаправления poison-pill в DLQ.</param>
/// <param name="metrics">Синглтон метрик Kafka.</param>
public sealed class InventoryKafkaEventProcessor(
    IInventoryEventProducer producer,
    InventoryKafkaMetrics metrics)
{
    /// <summary>
    /// Обрабатывает одно сообщение из партиции Kafka: декодирует, передаёт в <paramref name="handler"/>
    /// либо отправляет некорректное сообщение в DLQ-топик.
    /// </summary>
    /// <param name="sourceTopic">Исходный топик.</param>
    /// <param name="message">Входящее сообщение <c>Confluent.Kafka</c>.</param>
    /// <param name="handler">Целевой обработчик валидного события.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns><c>true</c>, если offset можно фиксировать (успех либо DLQ-изоляция).</returns>
    public async Task<bool> ProcessAsync(
        string sourceTopic,
        Message<string, byte[]>? message,
        IInventoryKafkaEventHandler handler,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceTopic);
        ArgumentNullException.ThrowIfNull(handler);

        if (!KafkaMessageCodec.TryDecode(message, out var envelope, out var failureReason)
            || envelope is null)
        {
            await producer.PublishDeadLetterAsync(
                sourceTopic,
                message?.Key,
                message?.Value ?? Array.Empty<byte>(),
                failureReason ?? "decode_failed",
                cancellationToken);
            return true;
        }

        try
        {
            await handler.HandleAsync(envelope, cancellationToken);
            metrics.RecordConsumed(sourceTopic, envelope.EventType, "success");
            return true;
        }
        catch (Exception)
        {
            metrics.RecordConsumed(sourceTopic, envelope.EventType, "failure");
            throw;
        }
    }
}
