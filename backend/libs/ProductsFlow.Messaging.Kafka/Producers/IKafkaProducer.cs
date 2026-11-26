using Confluent.Kafka;
using ProductsFlow.Messaging.Kafka.Serialization;

namespace ProductsFlow.Messaging.Kafka.Producers;

/// <summary>
/// Базовый платформенный контракт публикации событий и DLQ-сообщений в Apache Kafka.
/// </summary>
public interface IKafkaProducer
{
    /// <summary>
    /// Публикует конверт <paramref name="envelope"/> в указанный <paramref name="topic"/> и ожидает подтверждения брокера.
    /// </summary>
    /// <param name="topic">Целевой топик Apache Kafka.</param>
    /// <param name="envelope">Транспортный конверт сообщения.</param>
    /// <param name="aggregateIdHeaderName">Имя заголовка идентификатора агрегата (по умолчанию <see cref="KafkaHeaders.AggregateId"/>).</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Результат подтверждённой доставки <see cref="DeliveryResult{TKey, TValue}"/>.</returns>
    Task<DeliveryResult<string, byte[]>> PublishAsync(
        string topic,
        KafkaEnvelope envelope,
        string aggregateIdHeaderName = KafkaHeaders.AggregateId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Перенаправляет некорректное сообщение в DLQ-топик <c>&lt;sourceTopic&gt;.dlq.v1</c>.
    /// </summary>
    /// <param name="sourceTopic">Исходный топик.</param>
    /// <param name="partitionKey">Исходный ключ партиционирования (либо <c>null</c>).</param>
    /// <param name="rawPayload">Исходные байты сообщения.</param>
    /// <param name="reason">Код причины маршрутизации в DLQ.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Имя DLQ-топика, в который записано сообщение.</returns>
    Task<string> PublishDeadLetterAsync(
        string sourceTopic,
        string? partitionKey,
        byte[] rawPayload,
        string reason,
        CancellationToken cancellationToken = default);
}
