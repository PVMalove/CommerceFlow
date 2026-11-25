using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Структурная заглушка продюсера Apache Kafka для Шага 0 (до внедрения полного транспорта Kafka).
/// </summary>
/// <param name="optionsMonitor">Монитор конфигурации Kafka для отслеживания параметров без перезапуска.</param>
/// <param name="logger">Журнал диагностических событий без раскрытия секретов.</param>
internal sealed class PlaceholderOrderEventProducer(
    IOptionsMonitor<OrderKafkaOptions> optionsMonitor,
    ILogger<PlaceholderOrderEventProducer> logger) : IOrderEventProducer
{
    /// <inheritdoc />
    public Task PublishAsync(OrderKafkaEnvelope envelope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentException.ThrowIfNullOrWhiteSpace(envelope.EventType);
        ArgumentException.ThrowIfNullOrWhiteSpace(envelope.PayloadJson);
        cancellationToken.ThrowIfCancellationRequested();

        var partitionKey = OrderKafkaTopics.FormatOrderPartitionKey(envelope.OrderId);
        var options = optionsMonitor.CurrentValue;

        logger.LogInformation(
            "Step 0 Kafka placeholder skipped transport publish for event {EventType} ({EventId}) to topic {Topic} with partition key {PartitionKey}.",
            envelope.EventType,
            envelope.EventId,
            options.OrderEventsTopic,
            partitionKey);

        return Task.CompletedTask;
    }
}
