using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Support.Domain.Aggregates;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Application.Tickets;

/// <summary>
/// Управляет созданием обращения, перепиской и операторскими переходами.
/// </summary>
public sealed class ChangeSupportTicket
{
    private readonly ISupportTicketStore store;

    /// <summary>
    /// Подключает транзакционное хранилище обращений.
    /// </summary>
    public ChangeSupportTicket(ISupportTicketStore store)
    {
        this.store = store;
    }

    /// <summary>
    /// Создаёт обращение и обязательное первое сообщение.
    /// </summary>
    public async Task<Result<TicketDetail, DomainError>> CreateAsync(SupportActor actor, string subject, string body,
        CancellationToken cancellationToken)
    {
        var ticket = Ticket.Create(actor.Id, subject, body);
        return ticket.IsFailure
            ? Result.Failure<TicketDetail, DomainError>(ticket.Error)
            : await this.store.CreateAsync(ticket.Value, cancellationToken);
    }

    /// <summary>
    /// Добавляет сообщение, соблюдая правила статуса обращения.
    /// </summary>
    public Task<Result<SupportTicketView, DomainError>> AddAsync(Guid id, SupportActor actor, string body,
        CancellationToken cancellationToken)
    {
        return this.store.ChangeAsync(id, actor, null,
            ticket => ticket.AddMessage(actor.Id, body, actor.Category), cancellationToken);
    }

    /// <summary>
    /// Изменяет собственное сообщение участника.
    /// </summary>
    public Task<Result<SupportTicketView, DomainError>> EditAsync(Guid id, Guid messageId, SupportActor actor,
        string body, CancellationToken cancellationToken)
    {
        return this.store.ChangeAsync(id, actor, null,
            ticket => ticket.EditMessage(messageId, actor.Id, body, actor.Category), cancellationToken);
    }

    /// <summary>
    /// Мягко удаляет сообщение с учётом полномочий модератора.
    /// </summary>
    public Task<Result<SupportTicketView, DomainError>> DeleteAsync(Guid id, Guid messageId, SupportActor actor,
        CancellationToken cancellationToken)
    {
        return this.store.ChangeAsync(id, actor, null,
            ticket => ticket.DeleteMessage(messageId, actor.Id, actor.Category), cancellationToken);
    }

    /// <summary>
    /// Переводит обращение в следующий статус от имени оператора.
    /// </summary>
    public Task<Result<SupportTicketView, DomainError>> StatusAsync(Guid id, SupportActor actor, TicketStatus status,
        int? version, CancellationToken cancellationToken)
    {
        if (!actor.IsOperator)
        {
            return Task.FromResult(Result.Failure<SupportTicketView, DomainError>(SupportTicketErrors.Forbidden()));
        }

        return this.store.ChangeAsync(id, actor, version, ticket => ticket.ChangeStatus(status, actor.Category),
            cancellationToken);
    }
}
