namespace ProductsFlow.Support.Domain.Snapshots;

/// <summary>
/// Снимок сообщения обращения для восстановления без повторного выполнения операций.
/// </summary>
/// <param name="Id">Идентификатор записи.</param>
/// <param name="TicketId">Идентификатор обращения.</param>
/// <param name="AuthorId">Идентификатор автора; <c>null</c> означает обезличенную или системную запись.</param>
/// <param name="Body">Текст сообщения.</param>
/// <param name="CreatedAt">Время создания записи с часовым поясом.</param>
/// <param name="IsSystem">Признак сообщения, созданного системой.</param>
/// <param name="IsDeleted">Признак удаления или обезличивания.</param>
public sealed record TicketMessageState(
    Guid Id,
    Guid TicketId,
    Guid? AuthorId,
    string Body,
    DateTimeOffset CreatedAt,
    bool IsSystem,
    bool IsDeleted);
