using Confluent.Kafka;

namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Фабрика продакшен-конфигураций <see cref="ProducerConfig"/> и <see cref="ConsumerConfig"/> для <c>Confluent.Kafka</c>.
/// Фиксирует строгие инварианты надёжности: <c>Acks.All</c>, идемпотентный продюсер, сжатие <c>Lz4</c>,
/// <c>CooperativeSticky</c> ребалансировку, <c>ReadCommitted</c> и ручное подтверждение offset (<c>EnableAutoCommit = false</c>).
/// </summary>
public static class OrderKafkaConfigFactory
{
    /// <summary>
    /// Формирует конфигурацию идемпотентного продюсера Kafka.
    /// </summary>
    /// <param name="options">Провалидированные параметры Kafka сервиса Order.</param>
    /// <returns>Готовый <see cref="ProducerConfig"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> равен <c>null</c>.</exception>
    public static ProducerConfig CreateProducerConfig(OrderKafkaOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return new ProducerConfig
        {
            BootstrapServers = options.BootstrapServers,
            ClientId = options.ClientId,
            Acks = Acks.All,
            EnableIdempotence = options.EnableIdempotence,
            MaxInFlight = options.MaxInFlightRequestsPerConnection,
            CompressionType = CompressionType.Lz4,
            LingerMs = options.LingerMs,
            BatchSize = options.BatchSizeBytes,
            RequestTimeoutMs = options.RequestTimeoutSeconds * 1000,
            MessageTimeoutMs = options.MessageTimeoutSeconds * 1000,
            SocketKeepaliveEnable = true
        };
    }

    /// <summary>
    /// Формирует конфигурацию консьюмера Kafka с ручным управлением offset и кооперативной ребалансировкой.
    /// </summary>
    /// <param name="options">Провалидированные параметры Kafka сервиса Order.</param>
    /// <returns>Готовый <see cref="ConsumerConfig"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> равен <c>null</c>.</exception>
    public static ConsumerConfig CreateConsumerConfig(OrderKafkaOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return new ConsumerConfig
        {
            BootstrapServers = options.BootstrapServers,
            ClientId = options.ClientId,
            GroupId = options.ConsumerGroupId,
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false,
            EnableAutoOffsetStore = false,
            PartitionAssignmentStrategy = PartitionAssignmentStrategy.CooperativeSticky,
            IsolationLevel = IsolationLevel.ReadCommitted,
            MaxPollIntervalMs = options.MaxPollIntervalMs,
            SocketKeepaliveEnable = true
        };
    }
}
