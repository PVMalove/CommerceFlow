using System.Globalization;
using System.Text;
using Confluent.Kafka;

namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Кодек сериализации и разбора сообщений <see cref="Message{TKey, TValue}"/> для Apache Kafka:
/// формирует <c>PartitionKey = OrderId</c>, UTF-8 JSON-тело и стандартные заголовки (<c>event-id</c>,
/// <c>event-type</c>, <c>order-id</c>, <c>schema-version</c>, <c>traceparent</c>).
/// </summary>
public static class OrderKafkaMessageCodec
{
    /// <summary>Заголовок уникального идентификатора события (для дедупликации на стороне консьюмера).</summary>
    public const string EventIdHeader = "event-id";

    /// <summary>Заголовок версионированного имени события или команды.</summary>
    public const string EventTypeHeader = "event-type";

    /// <summary>Заголовок идентификатора заказа.</summary>
    public const string OrderIdHeader = "order-id";

    /// <summary>Заголовок версии схемы полезной нагрузки.</summary>
    public const string SchemaVersionHeader = "schema-version";

    /// <summary>Заголовок MIME-типа полезной нагрузки.</summary>
    public const string ContentTypeHeader = "content-type";

    /// <summary>Заголовок W3C Trace Context для распределённой трассировки OpenTelemetry через Kafka.</summary>
    public const string TraceParentHeader = "traceparent";

    /// <summary>Заголовок причины маршрутизации сообщения в DLQ-топик.</summary>
    public const string DeadLetterReasonHeader = "dlq-reason";

    /// <summary>Заголовок исходного топика для DLQ-сообщений.</summary>
    public const string SourceTopicHeader = "dlq-source-topic";

    /// <summary>
    /// Кодирует <see cref="OrderKafkaEnvelope"/> в сообщение <c>Confluent.Kafka</c>.
    /// </summary>
    /// <param name="envelope">Транспортный конверт события заказа.</param>
    /// <param name="schemaVersion">Версия схемы полезной нагрузки (по умолчанию <c>1</c>).</param>
    /// <returns>Готовое сообщение <see cref="Message{TKey, TValue}"/>.</returns>
    public static Message<string, byte[]> Encode(OrderKafkaEnvelope envelope, int schemaVersion = 1)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentException.ThrowIfNullOrWhiteSpace(envelope.EventType);
        ArgumentException.ThrowIfNullOrWhiteSpace(envelope.PayloadJson);

        if (envelope.EventId == Guid.Empty)
        {
            throw new ArgumentException("EventId must not be empty.", nameof(envelope));
        }

        var partitionKey = OrderKafkaTopics.FormatOrderPartitionKey(envelope.OrderId);
        var headers = new Headers
        {
            { EventIdHeader, Encoding.UTF8.GetBytes(envelope.EventId.ToString("D")) },
            { EventTypeHeader, Encoding.UTF8.GetBytes(envelope.EventType) },
            { OrderIdHeader, Encoding.UTF8.GetBytes(partitionKey) },
            { SchemaVersionHeader, Encoding.UTF8.GetBytes(schemaVersion.ToString(CultureInfo.InvariantCulture)) },
            { ContentTypeHeader, "application/json"u8.ToArray() }
        };

        if (!string.IsNullOrWhiteSpace(envelope.TraceContext))
        {
            headers.Add(TraceParentHeader, Encoding.UTF8.GetBytes(envelope.TraceContext));
        }

        return new Message<string, byte[]>
        {
            Key = partitionKey,
            Value = Encoding.UTF8.GetBytes(envelope.PayloadJson),
            Timestamp = new Timestamp(envelope.OccurredAtUtc),
            Headers = headers
        };
    }

    /// <summary>
    /// Пытается декодировать входящее сообщение Kafka обратно в <see cref="OrderKafkaEnvelope"/> без выброса исключений.
    /// </summary>
    /// <param name="message">Входящее сообщение Kafka.</param>
    /// <param name="envelope">Декодированный конверт при успехе.</param>
    /// <param name="failureReason">Причина ошибки разбора при неудаче (для маршрутизации в DLQ).</param>
    /// <returns><c>true</c>, если сообщение валидно; иначе <c>false</c>.</returns>
    public static bool TryDecode(
        Message<string, byte[]>? message,
        out OrderKafkaEnvelope? envelope,
        out string? failureReason)
    {
        envelope = null;
        if (message is null || message.Value is null || message.Value.Length == 0)
        {
            failureReason = "empty_payload";
            return false;
        }

        var eventIdRaw = TryGetHeader(message.Headers, EventIdHeader);
        if (!Guid.TryParse(eventIdRaw, out var eventId) || eventId == Guid.Empty)
        {
            failureReason = "invalid_event_id_header";
            return false;
        }

        var eventType = TryGetHeader(message.Headers, EventTypeHeader);
        if (string.IsNullOrWhiteSpace(eventType))
        {
            failureReason = "missing_event_type_header";
            return false;
        }

        var orderIdRaw = TryGetHeader(message.Headers, OrderIdHeader) ?? message.Key;
        if (!Guid.TryParse(orderIdRaw, out var orderId) || orderId == Guid.Empty)
        {
            failureReason = "invalid_order_id";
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

        var traceContext = TryGetHeader(message.Headers, TraceParentHeader);
        var occurredAt = message.Timestamp.Type != TimestampType.NotAvailable
            ? new DateTimeOffset(message.Timestamp.UtcDateTime, TimeSpan.Zero)
            : DateTimeOffset.UnixEpoch;

        envelope = new OrderKafkaEnvelope(eventId, eventType, orderId, payloadJson, occurredAt, traceContext);
        failureReason = null;
        return true;
    }

    /// <summary>
    /// Извлекает UTF-8 строковое значение заголовка Kafka либо <c>null</c>, если заголовок отсутствует.
    /// </summary>
    /// <param name="headers">Набор заголовков сообщения Kafka.</param>
    /// <param name="name">Имя заголовка.</param>
    /// <returns>Значение заголовка либо <c>null</c>.</returns>
    public static string? TryGetHeader(Headers? headers, string name)
    {
        if (headers is null || !headers.TryGetLastBytes(name, out var bytes) || bytes is null || bytes.Length == 0)
        {
            return null;
        }

        return Encoding.UTF8.GetString(bytes);
    }
}
