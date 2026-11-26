using System.Globalization;
using System.Text;
using Confluent.Kafka;

namespace ProductsFlow.Messaging.Kafka.Serialization;

/// <summary>
/// Общий платформенный кодек кодирования и безопасного декодирования <see cref="KafkaEnvelope"/>
/// в формат <see cref="Message{TKey, TValue}"/> (<c>Confluent.Kafka</c>) со стандартными заголовками и W3C <c>traceparent</c>.
/// </summary>
public static class KafkaMessageCodec
{
    /// <summary>
    /// Кодирует <see cref="KafkaEnvelope"/> в сообщение <c>Confluent.Kafka</c>.
    /// </summary>
    /// <param name="envelope">Транспортный конверт.</param>
    /// <param name="schemaVersion">Версия схемы полезной нагрузки (по умолчанию <c>1</c>).</param>
    /// <param name="aggregateIdHeaderName">Имя заголовка идентификатора агрегата (по умолчанию <see cref="KafkaHeaders.AggregateId"/>).</param>
    /// <returns>Готовое сообщение <see cref="Message{TKey, TValue}"/>.</returns>
    public static Message<string, byte[]> Encode(
        KafkaEnvelope envelope,
        int schemaVersion = 1,
        string aggregateIdHeaderName = KafkaHeaders.AggregateId)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentException.ThrowIfNullOrWhiteSpace(envelope.EventType);
        ArgumentException.ThrowIfNullOrWhiteSpace(envelope.PartitionKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(envelope.PayloadJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(aggregateIdHeaderName);

        if (envelope.EventId == Guid.Empty)
        {
            throw new ArgumentException("EventId must not be empty.", nameof(envelope));
        }

        var headers = new Headers
        {
            { KafkaHeaders.EventId, Encoding.UTF8.GetBytes(envelope.EventId.ToString("D")) },
            { KafkaHeaders.EventType, Encoding.UTF8.GetBytes(envelope.EventType) },
            { aggregateIdHeaderName, Encoding.UTF8.GetBytes(envelope.PartitionKey) },
            {
                KafkaHeaders.SchemaVersion, Encoding.UTF8.GetBytes(schemaVersion.ToString(CultureInfo.InvariantCulture))
            },
            { KafkaHeaders.ContentType, "application/json"u8.ToArray() }
        };

        if (!string.IsNullOrWhiteSpace(envelope.TraceContext))
        {
            headers.Add(KafkaHeaders.TraceParent, Encoding.UTF8.GetBytes(envelope.TraceContext));
        }

        return new Message<string, byte[]>
        {
            Key = envelope.PartitionKey,
            Value = Encoding.UTF8.GetBytes(envelope.PayloadJson),
            Timestamp = new Timestamp(envelope.OccurredAtUtc),
            Headers = headers
        };
    }

    /// <summary>
    /// Безопасно декодирует входящее сообщение Kafka в <see cref="KafkaEnvelope"/> без выброса исключений.
    /// </summary>
    /// <param name="message">Входящее сообщение Kafka.</param>
    /// <param name="envelope">Декодированный конверт при успехе.</param>
    /// <param name="failureReason">Устойчивый код причины ошибки при неудаче (для маршрутизации в DLQ).</param>
    /// <param name="aggregateIdHeaderName">Имя заголовка идентификатора агрегата (по умолчанию <see cref="KafkaHeaders.AggregateId"/>).</param>
    /// <returns><c>true</c>, если сообщение валидно; иначе <c>false</c>.</returns>
    public static bool TryDecode(
        Message<string, byte[]>? message,
        out KafkaEnvelope? envelope,
        out string? failureReason,
        string aggregateIdHeaderName = KafkaHeaders.AggregateId)
    {
        envelope = null;
        if (message is null || message.Value is null || message.Value.Length == 0)
        {
            failureReason = "empty_payload";
            return false;
        }

        var eventIdRaw = KafkaHeaders.TryGet(message.Headers, KafkaHeaders.EventId);
        if (!Guid.TryParse(eventIdRaw, out var eventId) || eventId == Guid.Empty)
        {
            failureReason = "invalid_event_id_header";
            return false;
        }

        var eventType = KafkaHeaders.TryGet(message.Headers, KafkaHeaders.EventType);
        if (string.IsNullOrWhiteSpace(eventType))
        {
            failureReason = "missing_event_type_header";
            return false;
        }

        var partitionKey = KafkaHeaders.TryGet(message.Headers, aggregateIdHeaderName) ?? message.Key;
        if (string.IsNullOrWhiteSpace(partitionKey))
        {
            failureReason = "missing_partition_key";
            return false;
        }

        string payloadJson;
        try
        {
            payloadJson = Encoding.UTF8.GetString(message.Value);
        }
        catch (ArgumentException)
        {
            failureReason = "invalid_utf8_payload";
            return false;
        }

        var traceContext = KafkaHeaders.TryGet(message.Headers, KafkaHeaders.TraceParent);
        var occurredAt = message.Timestamp.Type != TimestampType.NotAvailable
            ? new DateTimeOffset(message.Timestamp.UtcDateTime, TimeSpan.Zero)
            : DateTimeOffset.UnixEpoch;

        envelope = new KafkaEnvelope(eventId, eventType, partitionKey, payloadJson, occurredAt, traceContext);
        failureReason = null;
        return true;
    }

    /// <summary>
    /// Создаёт DLQ-сообщение с сохранением исходного ключа, полезной нагрузки и диагностических заголовков.
    /// </summary>
    /// <param name="sourceTopic">Исходный топик.</param>
    /// <param name="partitionKey">Исходный ключ партиционирования.</param>
    /// <param name="rawPayload">Исходные байты сообщения.</param>
    /// <param name="reason">Код причины маршрутизации в DLQ.</param>
    /// <returns>Готовое DLQ-сообщение <see cref="Message{TKey, TValue}"/>.</returns>
    public static Message<string, byte[]> EncodeDeadLetter(
        string sourceTopic,
        string? partitionKey,
        byte[] rawPayload,
        string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceTopic);
        ArgumentNullException.ThrowIfNull(rawPayload);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        return new Message<string, byte[]>
        {
            Key = string.IsNullOrWhiteSpace(partitionKey) ? "unknown" : partitionKey,
            Value = rawPayload,
            Headers = new Headers
            {
                { KafkaHeaders.SourceTopic, Encoding.UTF8.GetBytes(sourceTopic) },
                { KafkaHeaders.DeadLetterReason, Encoding.UTF8.GetBytes(reason) }
            }
        };
    }
}
