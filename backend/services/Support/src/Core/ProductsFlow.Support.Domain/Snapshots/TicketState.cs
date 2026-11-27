using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Domain.Snapshots;

/// <summary>
/// Снимок обращения для восстановления без повторного выполнения операций.
/// </summary>
/// <param name="Id">Идентификатор записи.</param>
/// <param name="AuthorId">Идентификатор автора; <c>null</c> означает обезличенную или системную запись.</param>
/// <param name="Subject">Тема обращения.</param>
/// <param name="Status">Текущее состояние жизненного цикла.</param>
/// <param name="Messages">Сообщения обращения в порядке хранения.</param>
/// <param name="CreatedAt">Время создания записи с часовым поясом.</param>
public sealed record TicketState(
    Guid Id,
    Guid? AuthorId,
    string Subject,
    TicketStatus Status,
    IReadOnlyList<TicketMessageState> Messages,
    DateTimeOffset CreatedAt);
