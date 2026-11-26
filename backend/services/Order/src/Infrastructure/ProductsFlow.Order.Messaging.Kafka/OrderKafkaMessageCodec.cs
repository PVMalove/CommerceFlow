using Confluent.Kafka;
using ProductsFlow.Messaging.Kafka.Serialization;

namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Кодек сериализации и разбора сообщений <see cref="OrderKafkaEnvelope"/> поверх платформенного <see cref="KafkaMessageCodec"/>:
/// фиксирует <c>PartitionKey = OrderId</c> и валидирует заголовок <c>order-id</c> как непустой <see cref="Guid"/>.
/// </summary>
public static class OrderKafkaMessageCodec
{
    /// <summary>Заголовок уникального идентификатора события (для дедупликации на стороне консьюмера).</summary>
    public const string EventIdHeader = KafkaHeaders.EventId;

    /// <summary>Заголовок версионированного имени события или команды.</summary>
    public const string EventTypeHeader = KafkaHeaders.EventType;

    /// <summary>Заголовок идентификатора заказа.</summary>
    public const string OrderIdHeader = "order-id";

    /// <summary>Заголовок версии схемы полезной нагрузки.</summary>
    public const string SchemaVersionHeader = KafkaHeaders.SchemaVersion;

    /// <summary>Заголовок MIME-типа полезной нагрузки.</summary>
    public const string ContentTypeHeader = KafkaHeaders.ContentType;

    /// <summary>Заголовок W3C Trace Context для распределённой трассировки OpenTelemetry через Kafka.</summary>
    public const string TraceParentHeader = KafkaHeaders.TraceParent;

    /// <summary>Заголовок причины маршрутизации сообщения в DLQ-топик.</summary>
    public const string DeadLetterReasonHeader = KafkaHeaders.DeadLetterReason;

    /// <summary>Заголовок исходного топика для DLQ-сообщений.</summary>
    public const string SourceTopicHeader = KafkaHeaders.SourceTopic;

    /// <summary>
    /// Кодирует <see cref="OrderKafkaEnvelope"/> в сообщение <c>Confluent.Kafka</c>.
    /// </summary>
    /// <param name="envelope">Транспортный конверт события заказа.</param>
    /// <param name="schemaVersion">Версия схемы полезной нагрузки (по умолчанию <c>1</c>).</param>
    /// <returns>Готовое сообщение <see cref="Message{TKey, TValue}"/>.</returns>
    public static Message<string, byte[]> Encode(OrderKafkaEnvelope envelope, int schemaVersion = 1)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        var platformEnvelope = new KafkaEnvelope(
            envelope.EventId,
            envelope.EventType,
            OrderKafkaTopics.FormatOrderPartitionKey(envelope.OrderId),
            envelope.PayloadJson,
            envelope.OccurredAtUtc,
            envelope.TraceContext);

        return KafkaMessageCodec.Encode(platformEnvelope, schemaVersion, OrderIdHeader);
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
        if (!KafkaMessageCodec.TryDecode(message, out var platformEnvelope, out failureReason, OrderIdHeader)
            || platformEnvelope is null)
        {
            if (failureReason == "missing_partition_key")
            {
                failureReason = "invalid_order_id";
            }

            return false;
        }

        if (!Guid.TryParse(platformEnvelope.PartitionKey, out var orderId) || orderId == Guid.Empty)
        {
            failureReason = "invalid_order_id";
            return false;
        }

        envelope = new OrderKafkaEnvelope(
            platformEnvelope.EventId,
            platformEnvelope.EventType,
            orderId,
            platformEnvelope.PayloadJson,
            platformEnvelope.OccurredAtUtc,
            platformEnvelope.TraceContext);
        failureReason = null;
        return true;
    }

    /// <summary>
    /// Извлекает UTF-8 строковое значение заголовка Kafka либо <c>null</c>, если заголовок отсутствует.
    /// </summary>
    /// <param name="headers">Набор заголовков сообщения Kafka.</param>
    /// <param name="name">Имя заголовка.</param>
    /// <returns>Значение заголовка либо <c>null</c>.</returns>
    public static string? TryGetHeader(Headers? headers, string name) =>
        KafkaHeaders.TryGet(headers, name);
}
