using Confluent.Kafka;

namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Обработчик декодированного входящего сообщения ответа саги из топика Apache Kafka.
/// </summary>
public interface IOrderKafkaReplyHandler
{
    /// <summary>
    /// Применяет декодированный конверт ответа участника саги (Inventory / Payment) к оркестратору Order.
    /// </summary>
    /// <param name="envelope">Декодированный конверт Kafka.</param>
    /// <param name="cancellationToken">Токен отмены обработки.</param>
    /// <returns>Задача <see cref="Task"/>, завершающаяся после атомарного сохранения состояния в PostgreSQL.</returns>
    Task HandleAsync(OrderKafkaEnvelope envelope, CancellationToken cancellationToken = default);
}

/// <summary>
/// Процессор входящих сообщений ответов саги из Apache Kafka (<c>productsflow.order.saga.replies.v1</c>).
/// Реализует безопасный at-least-once разбор с защитой от poison-pill: битые сообщения перенаправляются в DLQ,
/// после чего вызывающий цикл консьюмера может безопасно зафиксировать offset без блокировки партиции.
/// </summary>
/// <param name="producer">Продюсер для отправки poison-pill сообщений в DLQ-топик.</param>
/// <param name="metrics">Синглтон метрик Kafka.</param>
public sealed class OrderKafkaReplyProcessor(
    IOrderEventProducer producer,
    OrderKafkaMetrics metrics)
{
    /// <summary>
    /// Обрабатывает одно сообщение из партиции Kafka: декодирует, передаёт в <paramref name="handler"/>
    /// либо изолирует некорректное сообщение в DLQ-топик.
    /// </summary>
    /// <param name="sourceTopic">Топик, из которого получено сообщение.</param>
    /// <param name="message">Входящее сообщение <c>Confluent.Kafka</c>.</param>
    /// <param name="handler">Целевой обработчик валидного ответа саги.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns><c>true</c>, если offset можно фиксировать (успешная обработка либо изоляция в DLQ); иначе <c>false</c>.</returns>
    public async Task<bool> ProcessAsync(
        string sourceTopic,
        Message<string, byte[]>? message,
        IOrderKafkaReplyHandler handler,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceTopic);
        ArgumentNullException.ThrowIfNull(handler);

        if (!OrderKafkaMessageCodec.TryDecode(message, out var envelope, out var failureReason)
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
