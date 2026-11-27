using ProductsFlow.Kernel.Domain.Abstractions;
using ProductsFlow.Support.Domain.Enums;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Domain.DomainEvents;

/// <summary>
/// Доменное событие обращения Support с явной меткой времени UTC (без скрытых вызовов <c>UtcNow</c>).
/// </summary>
/// <param name="EventType">Версионированное имя события.</param>
/// <param name="TicketId">Идентификатор обращения.</param>
/// <param name="MessageId">Идентификатор сообщения для изменения или дедупликации; <c>null</c> означает отсутствие значения.</param>
/// <param name="AuthorId">Идентификатор автора; <c>null</c> означает обезличенную или системную запись.</param>
/// <param name="ActorCategory">Категория участника: пользователь, администратор или система; <c>null</c> означает отсутствие значения.</param>
/// <param name="PreviousStatus">Предыдущее состояние обращения; <c>null</c> для событий без перехода статуса.</param>
/// <param name="Status">Текущее состояние жизненного цикла; <c>null</c> означает отсутствие значения.</param>
/// <param name="OccurredOnUtc">Явная метка времени возникновения события в UTC.</param>
/// <param name="EventId">Идентификатор доменного события (генерируется автоматически, если не задан).</param>
public sealed record TicketEvent(
    string EventType,
    Guid TicketId,
    Guid? MessageId = null,
    Guid? AuthorId = null,
    string? ActorCategory = null,
    TicketStatus? PreviousStatus = null,
    TicketStatus? Status = null,
    DateTimeOffset OccurredOnUtc = default,
    Guid EventId = default) : IDomainEvent
{
    /// <summary>
    /// Идентификатор доменного события.
    /// </summary>
    public Guid EventId { get; init; } = EventId == Guid.Empty ? Guid.NewGuid() : EventId;

    /// <summary>
    /// Время возникновения события в UTC.
    /// </summary>
    public DateTimeOffset OccurredOnUtc { get; init; } =
        OccurredOnUtc == default ? TimeProvider.System.GetUtcNow() : OccurredOnUtc;

    /// <summary>
    /// Smart Enum вида события, если имя соответствует известному типу.
    /// </summary>
    public SupportEventType? EventKind => SupportEventType.FromName(EventType);

    /// <summary>
    /// Имя вида агрегата для маршрутизации события.
    /// </summary>
    public string AggregateType => "Ticket";

    /// <summary>
    /// Идентификатор агрегата, породившего событие.
    /// </summary>
    public Guid AggregateId => TicketId;

    private static string StatusText(TicketStatus status) => status switch
    {
        TicketStatus.Open => "OPEN",
        TicketStatus.InProgress => "IN_PROGRESS",
        TicketStatus.Resolved => "RESOLVED",
        TicketStatus.Closed => "CLOSED",
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };

    /// <summary>
    /// Возвращает полезную нагрузку события в формате межсервисного контракта.
    /// </summary>
    /// <returns>Набор полей межсервисного контракта события.</returns>
    public IReadOnlyDictionary<string, object?> ToPayload()
    {
        var payload = new Dictionary<string, object?>
        {
            ["ticket_id"] = TicketId.ToString("D")
        };
        if (AuthorId is { } author)
        {
            payload["author_id"] = author.ToString("D");
        }

        if (MessageId is { } message)
        {
            payload["message_id"] = message.ToString("D");
        }

        if (ActorCategory is not null)
        {
            payload["actor_category"] = ActorCategory;
        }

        if (PreviousStatus is { } previous)
        {
            payload["previous_status"] = StatusText(previous);
        }

        if (Status is { } status)
        {
            payload["status"] = StatusText(status);
        }

        return payload;
    }
}
