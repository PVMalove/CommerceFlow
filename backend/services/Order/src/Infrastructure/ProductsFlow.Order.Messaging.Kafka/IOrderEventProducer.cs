namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Контракт публикации событий и команд микросервиса Order в топики Apache Kafka.
/// </summary>
public interface IOrderEventProducer
{
    /// <summary>
    /// Публикует конверт события заказа с партиционированием по <see cref="OrderKafkaEnvelope.OrderId"/>.
    /// </summary>
    /// <param name="envelope">Транспортный конверт события заказа.</param>
    /// <param name="cancellationToken">Токен отмены публикации.</param>
    /// <returns>Задача <see cref="Task"/>, завершающаяся после обработки отправки.</returns>
    Task PublishAsync(OrderKafkaEnvelope envelope, CancellationToken cancellationToken = default);
}
