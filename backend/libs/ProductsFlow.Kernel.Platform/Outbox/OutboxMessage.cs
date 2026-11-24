namespace ProductsFlow.Kernel.Platform.Outbox;

/// <summary>
/// Сохранённое событие с результатом отправки, числом попыток и сроком повтора.
/// </summary>
/// <param name="Id">Идентификатор записи.</param>
/// <param name="AggregateType">Имя вида агрегата для маршрутизации события.</param>
/// <param name="AggregateId">Идентификатор агрегата, создавшего событие.</param>
/// <param name="EventType">Версионированное имя события.</param>
/// <param name="Payload">Полезная нагрузка в формате межсервисного контракта; <c>null</c> означает отсутствие значения.</param>
/// <param name="OccurredAt">Время возникновения события с часовым поясом.</param>
/// <param name="PublishedAt">Время подтверждения отправки; <c>null</c> означает отсутствие подтверждения.</param>
/// <param name="Attempts">Число выполненных неуспешных отправок.</param>
/// <param name="NextAttemptAt">Срок следующей попытки; <c>null</c> не откладывает отправку.</param>
/// <param name="TraceContext">Контекст распределённой трассировки либо <c>null</c>.</param>
public sealed record OutboxMessage(
    long Id,
    string AggregateType,
    Guid AggregateId,
    string EventType,
    IReadOnlyDictionary<string, object?> Payload,
    DateTimeOffset OccurredAt,
    DateTimeOffset? PublishedAt = null,
    int Attempts = 0,
    DateTimeOffset? NextAttemptAt = null,
    string? TraceContext = null);
