using System.Text;
using Confluent.Kafka;

namespace ProductsFlow.Messaging.Kafka.Serialization;

/// <summary>
/// Канонические имена заголовков Kafka, суффикс DLQ и безопасные хелперы чтения заголовков для всех сервисов ProductsFlow.
/// </summary>
public static class KafkaHeaders
{
    /// <summary>Заголовок уникального идентификатора события (для идемпотентной дедупликации).</summary>
    public const string EventId = "event-id";

    /// <summary>Заголовок версионированного имени события или команды.</summary>
    public const string EventType = "event-type";

    /// <summary>Базовый заголовок идентификатора агрегата / ключа сущности.</summary>
    public const string AggregateId = "aggregate-id";

    /// <summary>Заголовок версии схемы полезной нагрузки.</summary>
    public const string SchemaVersion = "schema-version";

    /// <summary>Заголовок MIME-типа полезной нагрузки.</summary>
    public const string ContentType = "content-type";

    /// <summary>Заголовок W3C Trace Context для распределённой трассировки OpenTelemetry через Kafka.</summary>
    public const string TraceParent = "traceparent";

    /// <summary>Заголовок причины маршрутизации poison-pill сообщения в DLQ-топик.</summary>
    public const string DeadLetterReason = "dlq-reason";

    /// <summary>Заголовок исходного топика для DLQ-сообщений.</summary>
    public const string SourceTopic = "dlq-source-topic";

    /// <summary>Стандартный суффикс DLQ-топиков платформы.</summary>
    public const string DeadLetterSuffix = ".dlq.v1";

    /// <summary>
    /// Извлекает UTF-8 строковое значение заголовка Kafka либо <c>null</c>, если заголовок отсутствует или пуст.
    /// </summary>
    /// <param name="headers">Набор заголовков сообщения Kafka.</param>
    /// <param name="name">Имя заголовка.</param>
    /// <returns>Строковое значение заголовка либо <c>null</c>.</returns>
    public static string? TryGet(Headers? headers, string name)
    {
        if (headers is null || !headers.TryGetLastBytes(name, out var bytes) || bytes is null || bytes.Length == 0)
        {
            return null;
        }

        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>
    /// Формирует имя DLQ-топика с суффиксом <see cref="DeadLetterSuffix"/> (идемпотентно — без двойного суффикса).
    /// </summary>
    /// <param name="sourceTopic">Исходный топик Kafka.</param>
    /// <returns>Имя DLQ-топика.</returns>
    /// <exception cref="ArgumentException"><paramref name="sourceTopic"/> пуст или состоит из пробелов.</exception>
    public static string FormatDeadLetterTopic(string sourceTopic)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceTopic);
        return sourceTopic.EndsWith(DeadLetterSuffix, StringComparison.Ordinal)
            ? sourceTopic
            : string.Concat(sourceTopic, DeadLetterSuffix);
    }
}
