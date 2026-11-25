namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Контракт публикации событий, команд и DLQ-сообщений микросервиса Order в топики Apache Kafka.
/// </summary>
public interface IOrderEventProducer
{
    /// <summary>
    /// Публикует конверт события заказа с партиционированием по <see cref="OrderKafkaEnvelope.OrderId"/>
    /// и ожидает подтверждения брокера (<c>acks=all</c>).
    /// </summary>
    /// <param name="envelope">Транспортный конверт события заказа.</param>
    /// <param name="cancellationToken">Токен отмены публикации.</param>
    /// <returns>Задача <see cref="Task"/>, завершающаяся после подтверждённой записи в партицию Kafka.</returns>
    Task PublishAsync(OrderKafkaEnvelope envelope, CancellationToken cancellationToken = default);

    /// <summary>
    /// Отправляет неисправимое (poison-pill) сообщение в DLQ-топик <c>&lt;sourceTopic&gt;.dlq.v1</c> с указанием причины.
    /// </summary>
    /// <param name="sourceTopic">Исходный топик, из которого поступило сообщение.</param>
    /// <param name="partitionKey">Исходный ключ партиционирования (либо <c>null</c>).</param>
    /// <param name="rawPayload">Исходные байты сообщения.</param>
    /// <param name="reason">Устойчивый код причины маршрутизации в DLQ.</param>
    /// <param name="cancellationToken">Токен отмены публикации.</param>
    /// <returns>Задача <see cref="Task"/>, завершающаяся после записи в DLQ-топик.</returns>
    Task PublishDeadLetterAsync(
        string sourceTopic,
        string? partitionKey,
        byte[] rawPayload,
        string reason,
        CancellationToken cancellationToken = default);
}
