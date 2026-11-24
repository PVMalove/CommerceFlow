namespace ProductsFlow.Kernel.Platform.EventSourcing;

/// <summary>
/// Описывает неизменяемое событие перед назначением последовательной версии хранилищем.
/// </summary>
/// <param name="EventId">Глобально уникальный идентификатор события в базе сервиса.</param>
/// <param name="EventType">Стабильное имя события с версией схемы, без CLR-имени типа.</param>
/// <param name="Data">JSON-объект данных события.</param>
/// <param name="OccurredAt">Время возникновения события, сохраняемое в UTC.</param>
/// <param name="ActorId">Идентификатор проверенного инициатора либо <c>null</c>.</param>
/// <param name="TraceContext">Разрешённый контекст трассировки либо <c>null</c>; секреты не допускаются.</param>
public sealed record PendingEvent(
    Guid EventId,
    string EventType,
    string Data,
    DateTimeOffset OccurredAt,
    Guid? ActorId = null,
    string? TraceContext = null);
