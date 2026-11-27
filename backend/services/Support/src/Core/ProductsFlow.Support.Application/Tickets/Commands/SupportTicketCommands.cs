using FluentValidation;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Application.Tickets.Commands;

/// <summary>
/// Команда создания нового обращения и его первого сообщения.
/// </summary>
/// <param name="Actor">Участник, создающий обращение.</param>
/// <param name="Subject">Тема обращения (1..200 символов).</param>
/// <param name="Body">Текст первого сообщения (1..10000 символов).</param>
public sealed record CreateSupportTicketCommand(
    SupportActor Actor,
    string Subject,
    string Body) : ICommand<TicketDetail>;

/// <summary>
/// Валидатор команды <see cref="CreateSupportTicketCommand"/> (<c>Singleton</c>).
/// </summary>
public sealed class CreateSupportTicketCommandValidator : AbstractValidator<CreateSupportTicketCommand>
{
    /// <summary>
    /// Настраивает правила проверки автора, темы и текста первого сообщения.
    /// </summary>
    public CreateSupportTicketCommandValidator()
    {
        RuleFor(x => x.Actor).NotNull();
        RuleFor(x => x.Actor.Id).NotEmpty().When(x => x.Actor is not null);
        RuleFor(x => x.Subject)
            .Must(s => !string.IsNullOrWhiteSpace(s) && s.Trim().Length <= TicketSubject.MaxLength)
            .WithErrorCode("invalid_subject")
            .WithMessage("Тема обращения должна содержать от 1 до 200 символов");
        RuleFor(x => x.Body)
            .Must(b => !string.IsNullOrWhiteSpace(b) && b.Trim().Length <= TicketMessageBody.MaxLength)
            .WithErrorCode("invalid_first_message")
            .WithMessage("Сообщение должно содержать от 1 до 10000 символов");
    }
}

/// <summary>
/// Команда добавления сообщения в существующее обращение.
/// </summary>
/// <param name="TicketId">Идентификатор обращения.</param>
/// <param name="Actor">Участник операции.</param>
/// <param name="Body">Текст сообщения (1..10000 символов).</param>
public sealed record AddTicketMessageCommand(
    Guid TicketId,
    SupportActor Actor,
    string Body) : ICommand<SupportTicketView>;

/// <summary>
/// Валидатор команды <see cref="AddTicketMessageCommand"/> (<c>Singleton</c>).
/// </summary>
public sealed class AddTicketMessageCommandValidator : AbstractValidator<AddTicketMessageCommand>
{
    /// <summary>
    /// Настраивает правила проверки идентификатора обращения, участника и текста сообщения.
    /// </summary>
    public AddTicketMessageCommandValidator()
    {
        RuleFor(x => x.TicketId).NotEmpty();
        RuleFor(x => x.Actor).NotNull();
        RuleFor(x => x.Actor.Id).NotEmpty().When(x => x.Actor is not null);
        RuleFor(x => x.Body)
            .Must(b => !string.IsNullOrWhiteSpace(b) && b.Trim().Length <= TicketMessageBody.MaxLength)
            .WithErrorCode("invalid_body")
            .WithMessage("Сообщение должно содержать от 1 до 10000 символов");
    }
}

/// <summary>
/// Команда редактирования собственного сообщения в обращении.
/// </summary>
/// <param name="TicketId">Идентификатор обращения.</param>
/// <param name="MessageId">Идентификатор сообщения.</param>
/// <param name="Actor">Участник операции.</param>
/// <param name="Body">Новый текст сообщения (1..10000 символов).</param>
public sealed record EditTicketMessageCommand(
    Guid TicketId,
    Guid MessageId,
    SupportActor Actor,
    string Body) : ICommand<SupportTicketView>;

/// <summary>
/// Валидатор команды <see cref="EditTicketMessageCommand"/> (<c>Singleton</c>).
/// </summary>
public sealed class EditTicketMessageCommandValidator : AbstractValidator<EditTicketMessageCommand>
{
    /// <summary>
    /// Настраивает правила проверки идентификаторов обращения, сообщения и нового текста.
    /// </summary>
    public EditTicketMessageCommandValidator()
    {
        RuleFor(x => x.TicketId).NotEmpty();
        RuleFor(x => x.MessageId).NotEmpty();
        RuleFor(x => x.Actor).NotNull();
        RuleFor(x => x.Actor.Id).NotEmpty().When(x => x.Actor is not null);
        RuleFor(x => x.Body)
            .Must(b => !string.IsNullOrWhiteSpace(b) && b.Trim().Length <= TicketMessageBody.MaxLength)
            .WithErrorCode("invalid_body")
            .WithMessage("Сообщение должно содержать от 1 до 10000 символов");
    }
}

/// <summary>
/// Команда мягкого удаления сообщения в обращении.
/// </summary>
/// <param name="TicketId">Идентификатор обращения.</param>
/// <param name="MessageId">Идентификатор сообщения.</param>
/// <param name="Actor">Участник операции.</param>
public sealed record DeleteTicketMessageCommand(
    Guid TicketId,
    Guid MessageId,
    SupportActor Actor) : ICommand<SupportTicketView>;

/// <summary>
/// Валидатор команды <see cref="DeleteTicketMessageCommand"/> (<c>Singleton</c>).
/// </summary>
public sealed class DeleteTicketMessageCommandValidator : AbstractValidator<DeleteTicketMessageCommand>
{
    /// <summary>
    /// Настраивает правила проверки идентификаторов обращения, сообщения и участника.
    /// </summary>
    public DeleteTicketMessageCommandValidator()
    {
        RuleFor(x => x.TicketId).NotEmpty();
        RuleFor(x => x.MessageId).NotEmpty();
        RuleFor(x => x.Actor).NotNull();
        RuleFor(x => x.Actor.Id).NotEmpty().When(x => x.Actor is not null);
    }
}

/// <summary>
/// Команда операторского перевода статуса обращения с необязательной оптимистичной версией.
/// </summary>
/// <param name="TicketId">Идентификатор обращения.</param>
/// <param name="Actor">Участник операции (должен обладать правами оператора).</param>
/// <param name="Status">Целевой статус жизненного цикла.</param>
/// <param name="Version">Ожидаемая версия строки обращения для оптимистичной блокировки.</param>
public sealed record ChangeTicketStatusCommand(
    Guid TicketId,
    SupportActor Actor,
    TicketStatus Status,
    int? Version = null) : ICommand<SupportTicketView>;

/// <summary>
/// Валидатор команды <see cref="ChangeTicketStatusCommand"/> (<c>Singleton</c>).
/// </summary>
public sealed class ChangeTicketStatusCommandValidator : AbstractValidator<ChangeTicketStatusCommand>
{
    /// <summary>
    /// Настраивает правила проверки идентификатора, участника, статуса и версии.
    /// </summary>
    public ChangeTicketStatusCommandValidator()
    {
        RuleFor(x => x.TicketId).NotEmpty();
        RuleFor(x => x.Actor).NotNull();
        RuleFor(x => x.Actor.Id).NotEmpty().When(x => x.Actor is not null);
        RuleFor(x => x.Status).IsInEnum();
        RuleFor(x => x.Version).GreaterThan(0).When(x => x.Version.HasValue);
    }
}
