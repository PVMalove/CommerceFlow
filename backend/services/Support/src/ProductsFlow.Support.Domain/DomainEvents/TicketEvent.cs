using ProductsFlow.Kernel.Domain.Abstractions;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Domain.DomainEvents;

/// <summary>
/// Событие обращения с участником и изменениями сообщения или статуса.
/// </summary>
/// <param name="EventType">Версионированное имя события.</param>
/// <param name="TicketId">Идентификатор обращения.</param>
/// <param name="MessageId">Идентификатор сообщения для изменения или дедупликации; <c>null</c> означает отсутствие значения.</param>
/// <param name="AuthorId">Идентификатор автора; <c>null</c> означает обезличенную или системную запись.</param>
/// <param name="ActorCategory">Категория участника: пользователь, администратор или система; <c>null</c> означает отсутствие значения.</param>
/// <param name="PreviousStatus">Предыдущее состояние обращения; <c>null</c> для событий без перехода статуса.</param>
/// <param name="Status">Текущее состояние жизненного цикла; <c>null</c> означает отсутствие значения.</param>
public sealed record TicketEvent(
    string EventType,
    Guid TicketId,
    Guid? MessageId = null,
    Guid? AuthorId = null,
    string? ActorCategory = null,
    TicketStatus? PreviousStatus = null,
    TicketStatus? Status = null) : IDomainEvent
{
    /// <summary>
    /// Идентификатор доменного события.
    /// </summary>
    public Guid EventId
    {
        get;
    } = Guid.NewGuid();

    /// <summary>
    /// Время возникновения события в UTC.
    /// </summary>
    public DateTimeOffset OccurredOnUtc
    {
        get;
    } = DateTimeOffset.UtcNow;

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
            ["ticket_id"] = TicketId.ToString()
        };
        if (AuthorId is { } author)
        {
            payload["author_id"] = author.ToString();
        }

        if (MessageId is { } message)
        {
            payload["message_id"] = message.ToString();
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
