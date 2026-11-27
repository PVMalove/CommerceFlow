using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Support.Domain.Aggregates;

namespace ProductsFlow.Support.Application.Tickets.Commands;

/// <summary>
/// Обработчик команды <see cref="CreateSupportTicketCommand"/>.
/// </summary>
/// <param name="store">Транзакционное хранилище обращений.</param>
/// <param name="clock">Источник времени UTC.</param>
public sealed class CreateSupportTicketCommandHandler(
    ISupportTicketStore store,
    TimeProvider clock) : ICommandHandler<CreateSupportTicketCommand, TicketDetail>
{
    /// <inheritdoc />
    public async Task<Result<TicketDetail, DomainError>> Handle(
        CreateSupportTicketCommand command,
        CancellationToken cancellationToken)
    {
        var ticket = Ticket.Create(command.Actor.Id, command.Subject, command.Body, clock.GetUtcNow());
        return ticket.IsFailure
            ? Result.Failure<TicketDetail, DomainError>(ticket.Error)
            : await store.CreateAsync(ticket.Value, cancellationToken);
    }
}

/// <summary>
/// Обработчик команды <see cref="AddTicketMessageCommand"/>.
/// </summary>
/// <param name="store">Транзакционное хранилище обращений.</param>
/// <param name="clock">Источник времени UTC.</param>
public sealed class AddTicketMessageCommandHandler(
    ISupportTicketStore store,
    TimeProvider clock) : ICommandHandler<AddTicketMessageCommand, SupportTicketView>
{
    /// <inheritdoc />
    public Task<Result<SupportTicketView, DomainError>> Handle(
        AddTicketMessageCommand command,
        CancellationToken cancellationToken)
    {
        return store.ChangeAsync(
            command.TicketId,
            command.Actor,
            version: null,
            ticket => ticket.AddMessage(command.Actor.Id, command.Body, command.Actor.Category, utcNow: clock.GetUtcNow()),
            cancellationToken);
    }
}

/// <summary>
/// Обработчик команды <see cref="EditTicketMessageCommand"/>.
/// </summary>
/// <param name="store">Транзакционное хранилище обращений.</param>
/// <param name="clock">Источник времени UTC.</param>
public sealed class EditTicketMessageCommandHandler(
    ISupportTicketStore store,
    TimeProvider clock) : ICommandHandler<EditTicketMessageCommand, SupportTicketView>
{
    /// <inheritdoc />
    public Task<Result<SupportTicketView, DomainError>> Handle(
        EditTicketMessageCommand command,
        CancellationToken cancellationToken)
    {
        return store.ChangeAsync(
            command.TicketId,
            command.Actor,
            version: null,
            ticket => ticket.EditMessage(command.MessageId, command.Actor.Id, command.Body, command.Actor.Category, clock.GetUtcNow()),
            cancellationToken);
    }
}

/// <summary>
/// Обработчик команды <see cref="DeleteTicketMessageCommand"/>.
/// </summary>
/// <param name="store">Транзакционное хранилище обращений.</param>
/// <param name="clock">Источник времени UTC.</param>
public sealed class DeleteTicketMessageCommandHandler(
    ISupportTicketStore store,
    TimeProvider clock) : ICommandHandler<DeleteTicketMessageCommand, SupportTicketView>
{
    /// <inheritdoc />
    public Task<Result<SupportTicketView, DomainError>> Handle(
        DeleteTicketMessageCommand command,
        CancellationToken cancellationToken)
    {
        return store.ChangeAsync(
            command.TicketId,
            command.Actor,
            version: null,
            ticket => ticket.DeleteMessage(command.MessageId, command.Actor.Id, command.Actor.Category, clock.GetUtcNow()),
            cancellationToken);
    }
}

/// <summary>
/// Обработчик команды <see cref="ChangeTicketStatusCommand"/>.
/// </summary>
/// <param name="store">Транзакционное хранилище обращений.</param>
/// <param name="clock">Источник времени UTC.</param>
public sealed class ChangeTicketStatusCommandHandler(
    ISupportTicketStore store,
    TimeProvider clock) : ICommandHandler<ChangeTicketStatusCommand, SupportTicketView>
{
    /// <inheritdoc />
    public Task<Result<SupportTicketView, DomainError>> Handle(
        ChangeTicketStatusCommand command,
        CancellationToken cancellationToken)
    {
        if (!command.Actor.IsOperator)
        {
            return Task.FromResult(Result.Failure<SupportTicketView, DomainError>(SupportTicketErrors.Forbidden()));
        }

        return store.ChangeAsync(
            command.TicketId,
            command.Actor,
            command.Version,
            ticket => ticket.ChangeStatus(command.Status, command.Actor.Category, clock.GetUtcNow()),
            cancellationToken);
    }
}
