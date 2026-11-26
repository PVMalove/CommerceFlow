namespace ProductsFlow.Messaging.Kafka.Serialization;

/// <summary>
/// Общий платформенный транспортный конверт события или команды для Apache Kafka.
/// </summary>
/// <param name="EventId">Уникальный идентификатор сообщения для дедупликации на стороне консьюмера.</param>
/// <param name="EventType">Версионированное каноническое имя события или команды.</param>
/// <param name="PartitionKey">Детерминированный ключ партиционирования (обычно идентификатор агрегата).</param>
/// <param name="PayloadJson">Сериализованная JSON-нагрузка события.</param>
/// <param name="OccurredAtUtc">Метка времени возникновения события в UTC.</param>
/// <param name="TraceContext">Необязательный W3C <c>traceparent</c> для сквозной трассировки.</param>
public sealed record KafkaEnvelope(
    Guid EventId,
    string EventType,
    string PartitionKey,
    string PayloadJson,
    DateTimeOffset OccurredAtUtc,
    string? TraceContext = null);
