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
    private readonly TimeProvider clock;

    /// <summary>
    /// Подключает транзакционное хранилище обращений и источник времени UTC.
    /// </summary>
    /// <param name="store">Транзакционное хранилище обращений.</param>
    /// <param name="clock">Источник времени UTC (по умолчанию <see cref="TimeProvider.System"/>).</param>
    public ChangeSupportTicket(ISupportTicketStore store, TimeProvider? clock = null)
    {
        this.store = store;
        this.clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Создаёт обращение и обязательное первое сообщение.
    /// </summary>
    /// <param name="actor">Участник операции.</param>
    /// <param name="subject">Тема обращения.</param>
    /// <param name="body">Текст первого сообщения.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Детальное представление созданного обращения либо доменная ошибка.</returns>
    public async Task<Result<TicketDetail, DomainError>> CreateAsync(SupportActor actor, string subject, string body,
        CancellationToken cancellationToken)
    {
        var ticket = Ticket.Create(actor.Id, subject, body, this.clock.GetUtcNow());
        return ticket.IsFailure
            ? Result.Failure<TicketDetail, DomainError>(ticket.Error)
            : await this.store.CreateAsync(ticket.Value, cancellationToken);
    }

    /// <summary>
    /// Добавляет сообщение, соблюдая правила статуса обращения.
    /// </summary>
    /// <param name="id">Идентификатор обращения.</param>
    /// <param name="actor">Участник операции.</param>
    /// <param name="body">Текст сообщения.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Обновлённое представление обращения либо доменная ошибка.</returns>
    public Task<Result<SupportTicketView, DomainError>> AddAsync(Guid id, SupportActor actor, string body,
        CancellationToken cancellationToken)
    {
        return this.store.ChangeAsync(id, actor, null,
            ticket => ticket.AddMessage(actor.Id, body, actor.Category, utcNow: this.clock.GetUtcNow()),
            cancellationToken);
    }

    /// <summary>
    /// Изменяет собственное сообщение участника.
    /// </summary>
    /// <param name="id">Идентификатор обращения.</param>
    /// <param name="messageId">Идентификатор сообщения.</param>
    /// <param name="actor">Участник операции.</param>
    /// <param name="body">Новый текст сообщения.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Обновлённое представление обращения либо доменная ошибка.</returns>
    public Task<Result<SupportTicketView, DomainError>> EditAsync(Guid id, Guid messageId, SupportActor actor,
        string body, CancellationToken cancellationToken)
    {
        return this.store.ChangeAsync(id, actor, null,
            ticket => ticket.EditMessage(messageId, actor.Id, body, actor.Category, this.clock.GetUtcNow()),
            cancellationToken);
    }

    /// <summary>
    /// Мягко удаляет сообщение с учётом полномочий модератора.
    /// </summary>
    /// <param name="id">Идентификатор обращения.</param>
    /// <param name="messageId">Идентификатор сообщения.</param>
    /// <param name="actor">Участник операции.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Обновлённое представление обращения либо доменная ошибка.</returns>
    public Task<Result<SupportTicketView, DomainError>> DeleteAsync(Guid id, Guid messageId, SupportActor actor,
        CancellationToken cancellationToken)
    {
        return this.store.ChangeAsync(id, actor, null,
            ticket => ticket.DeleteMessage(messageId, actor.Id, actor.Category, this.clock.GetUtcNow()),
            cancellationToken);
    }

    /// <summary>
    /// Переводит обращение в следующий статус от имени оператора.
    /// </summary>
    /// <param name="id">Идентификатор обращения.</param>
    /// <param name="actor">Участник операции.</param>
    /// <param name="status">Целевой статус.</param>
    /// <param name="version">Ожидаемая версия для оптимистичной блокировки.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Обновлённое представление обращения либо доменная ошибка.</returns>
    public Task<Result<SupportTicketView, DomainError>> StatusAsync(Guid id, SupportActor actor, TicketStatus status,
        int? version, CancellationToken cancellationToken)
    {
        if (!actor.IsOperator)
        {
            return Task.FromResult(Result.Failure<SupportTicketView, DomainError>(SupportTicketErrors.Forbidden()));
        }

        return this.store.ChangeAsync(id, actor, version,
            ticket => ticket.ChangeStatus(status, actor.Category, this.clock.GetUtcNow()),
            cancellationToken);
    }
}
