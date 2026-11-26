using Confluent.Kafka;
using ProductsFlow.Messaging.Kafka.Configuration;

namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Фасад микросервиса Order поверх платформенной фабрики <see cref="KafkaConfigFactory"/> (<c>ProductsFlow.Messaging.Kafka</c>).
/// </summary>
public static class OrderKafkaConfigFactory
{
    /// <summary>
    /// Формирует конфигурацию идемпотентного продюсера Kafka для микросервиса Order.
    /// </summary>
    /// <param name="options">Провалидированные параметры Kafka сервиса Order.</param>
    /// <returns>Готовый <see cref="ProducerConfig"/>.</returns>
    public static ProducerConfig CreateProducerConfig(OrderKafkaOptions options) =>
        KafkaConfigFactory.CreateProducerConfig(options);

    /// <summary>
    /// Формирует конфигурацию консьюмера Kafka с ручным управлением offset и кооперативной ребалансировкой.
    /// </summary>
    /// <param name="options">Провалидированные параметры Kafka сервиса Order.</param>
    /// <returns>Готовый <see cref="ConsumerConfig"/>.</returns>
    public static ConsumerConfig CreateConsumerConfig(OrderKafkaOptions options) =>
        KafkaConfigFactory.CreateConsumerConfig(options);
}
