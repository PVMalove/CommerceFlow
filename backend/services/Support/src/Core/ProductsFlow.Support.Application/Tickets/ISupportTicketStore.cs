using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Support.Domain.Aggregates;

namespace ProductsFlow.Support.Application.Tickets;

/// <summary>
/// Читает историю и сохраняет рабочее состояние обращения под транзакционной защитой.
/// </summary>
public interface ISupportTicketStore
{
    /// <summary>
    /// Возвращает последние карточки каждого статуса.
    /// </summary>
    Task<IReadOnlyList<SupportTicketView>> ReadBoardAsync(SupportActor actor, CancellationToken cancellationToken);

    /// <summary>
    /// Возвращает курсорную страницу обращений.
    /// </summary>
    Task<TicketHistoryPage<SupportTicketView>> ReadHistoryAsync(Guid? authorId, TicketPageRequest page,
        CancellationToken cancellationToken);

    /// <summary>
    /// Возвращает обращение, доступное указанному участнику.
    /// </summary>
    Task<TicketDetail?> ReadAsync(Guid id, SupportActor actor, TicketPageRequest page,
        CancellationToken cancellationToken);

    /// <summary>
    /// Фиксирует создание обращения вместе с исходящими событиями.
    /// </summary>
    Task<Result<TicketDetail, DomainError>> CreateAsync(Ticket ticket, CancellationToken cancellationToken);

    /// <summary>
    /// Проверяет доступ и версию, применяет доменную операцию и фиксирует изменения.
    /// </summary>
    Task<Result<SupportTicketView, DomainError>> ChangeAsync(Guid id, SupportActor actor, int? version,
        Func<Ticket, UnitResult<DomainError>> change, CancellationToken cancellationToken);
}
