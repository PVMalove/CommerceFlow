using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Support.Application.Tickets;

/// <summary>
/// Возвращает доску, историю и переписку с учётом полномочий пользователя.
/// </summary>
public sealed class ReadSupportTickets
{
    private readonly ISupportTicketStore store;

    /// <summary>
    /// Подключает запросы к хранилищу обращений.
    /// </summary>
    public ReadSupportTickets(ISupportTicketStore store)
    {
        this.store = store;
    }

    /// <summary>
    /// Возвращает карточки для текущего участника.
    /// </summary>
    public Task<IReadOnlyList<SupportTicketView>> BoardAsync(SupportActor actor, CancellationToken cancellationToken)
    {
        return this.store.ReadBoardAsync(actor, cancellationToken);
    }

    /// <summary>
    /// Возвращает собственную либо операторскую историю.
    /// </summary>
    public async Task<Result<TicketHistoryPage<SupportTicketView>, DomainError>> HistoryAsync(SupportActor actor,
        bool all, TicketPageRequest page, CancellationToken cancellationToken)
    {
        if (all && !actor.IsOperator)
        {
            return Result.Failure<TicketHistoryPage<SupportTicketView>, DomainError>(SupportTicketErrors.Forbidden());
        }

        return Result.Success<TicketHistoryPage<SupportTicketView>, DomainError>(
            await this.store.ReadHistoryAsync(all ? null : actor.Id, page, cancellationToken));
    }

    /// <summary>
    /// Возвращает карточку с доступной страницей переписки.
    /// </summary>
    public async Task<Result<TicketDetail, DomainError>> DetailAsync(Guid id, SupportActor actor,
        bool requireOperator, TicketPageRequest page, CancellationToken cancellationToken)
    {
        if (requireOperator && !actor.IsOperator)
        {
            return Result.Failure<TicketDetail, DomainError>(SupportTicketErrors.Forbidden());
        }

        var detail = await this.store.ReadAsync(id, actor, page, cancellationToken);
        return detail is null
            ? Result.Failure<TicketDetail, DomainError>(SupportTicketErrors.NotFound())
            : Result.Success<TicketDetail, DomainError>(detail);
    }
}
