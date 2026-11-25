namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Транспортный конверт события или команды заказа для публикации в Apache Kafka.
/// </summary>
/// <param name="EventId">Уникальный идентификатор сообщения для идемпотентной дедупликации.</param>
/// <param name="EventType">Каноническое имя типа события или команды.</param>
/// <param name="OrderId">Идентификатор заказа, используемый в качестве ключа партиционирования.</param>
/// <param name="PayloadJson">Сериализованная JSON-нагрузка события.</param>
/// <param name="OccurredAtUtc">Метка времени возникновения события в UTC.</param>
/// <param name="TraceContext">Необязательный контекст распределённой трассировки W3C.</param>
public sealed record OrderKafkaEnvelope(
    Guid EventId,
    string EventType,
    Guid OrderId,
    string PayloadJson,
    DateTimeOffset OccurredAtUtc,
    string? TraceContext = null);
