using System.Text.Json;
using Confluent.Kafka;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Messaging.Kafka.Outbox;

namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Адаптер <see cref="IOutboxTransport"/> поверх Apache Kafka (<see cref="IOrderEventProducer"/>).
/// Вычисляет детерминированный <c>EventId</c> через платформенный <see cref="KafkaOutboxEventId"/>
/// и возвращает <c>false</c> при временной ошибке брокера <see cref="ProduceException{TKey, TValue}"/> без падения воркера.
/// </summary>
/// <param name="producer">Продюсер событий Order в Apache Kafka.</param>
public sealed class OrderKafkaOutboxTransport(IOrderEventProducer producer) : IOutboxTransport
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    /// <inheritdoc />
    public async Task<bool> PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        var eventId = CreateDeterministicEventId(message);
        var payloadJson = JsonSerializer.Serialize(message.Payload, SerializerOptions);
        var envelope = new OrderKafkaEnvelope(
            eventId,
            message.EventType,
            message.AggregateId,
            payloadJson,
            message.OccurredAt,
            message.TraceContext);

        try
        {
            await producer.PublishAsync(envelope, cancellationToken);
            return true;
        }
        catch (ProduceException<string, byte[]>)
        {
            return false;
        }
    }

    /// <summary>
    /// Формирует стабильный детерминированный идентификатор события из первичного ключа outbox и агрегата,
    /// делегируя расчёт общему платформенному <see cref="KafkaOutboxEventId.CreateDeterministic"/>.
    /// </summary>
    /// <param name="message">Запись Transactional Outbox.</param>
    /// <returns>Детерминированный непустой <see cref="Guid"/>.</returns>
    public static Guid CreateDeterministicEventId(OutboxMessage message) =>
        KafkaOutboxEventId.CreateDeterministic(message);
}
