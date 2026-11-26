using Confluent.Kafka;

namespace ProductsFlow.Messaging.Kafka.Configuration;

/// <summary>
/// Единая платформенная фабрика продакшен-конфигураций <see cref="ProducerConfig"/> и <see cref="ConsumerConfig"/>.
/// Закрепляет общие гарантии платформы ProductsFlow: <c>Acks.All</c>, идемпотентный продюсер, сжатие <c>Lz4</c>,
/// <c>CooperativeSticky</c> ребалансировку, <c>ReadCommitted</c> и ручное подтверждение offset (<c>EnableAutoCommit = false</c>).
/// </summary>
public static class KafkaConfigFactory
{
    /// <summary>
    /// Формирует конфигурацию идемпотентного продюсера Kafka.
    /// </summary>
    /// <param name="options">Провалидированные параметры подключения клиента Kafka.</param>
    /// <returns>Готовый экземпляр <see cref="ProducerConfig"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> равен <c>null</c>.</exception>
    public static ProducerConfig CreateProducerConfig(KafkaClientOptions options)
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
    /// <param name="options">Провалидированные параметры подключения клиента Kafka.</param>
    /// <returns>Готовый экземпляр <see cref="ConsumerConfig"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> равен <c>null</c>.</exception>
    public static ConsumerConfig CreateConsumerConfig(KafkaClientOptions options)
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
