namespace ProductsFlow.Kernel.Platform.Messaging;

/// <summary>
/// Доставка события без доступа обработчика к ACK/NACK транспорта.
/// </summary>
/// <param name="Body">Тело, действительное до завершения обработки; для отложенного использования нужна копия.</param>
/// <param name="MessageId">Идентификатор outbox отправителя либо <c>null</c>.</param>
/// <param name="EventType">Нормализованный тип AMQP; при отсутствии Type используется routing key.</param>
/// <param name="RoutingKey">Ключ текущей доставки, включая повторную доставку из retry-очереди.</param>
/// <param name="TraceContext">Разрешённые заголовки трассировки без bearer-токенов.</param>
public sealed record IncomingEvent(
    ReadOnlyMemory<byte> Body,
    string? MessageId,
    string EventType,
    string RoutingKey,
    IReadOnlyDictionary<string, string> TraceContext);
