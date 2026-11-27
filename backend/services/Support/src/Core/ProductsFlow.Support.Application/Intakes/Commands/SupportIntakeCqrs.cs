using CSharpFunctionalExtensions;
using FluentValidation;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Support.Application.Errors;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Application.Intakes.Commands;

/// <summary>
/// Команда идемпотентного приёма текстового или голосового обращения в очередь обработки (intake).
/// </summary>
/// <param name="AuthorId">Идентификатор автора.</param>
/// <param name="SourceKey">Ключ идемпотентности источника.</param>
/// <param name="Subject">Тема обращения (1..200 символов).</param>
/// <param name="Text">Необязательный текст обращения (если не передан аудиопоток).</param>
/// <param name="Audio">Необязательный поток аудиозаписи (если не передан текст).</param>
/// <param name="TelegramChatId">Необязательный идентификатор Telegram-чата для обратного уведомления.</param>
public sealed record AcceptSupportIntakeCommand(
    Guid AuthorId,
    string SourceKey,
    string Subject,
    string? Text,
    Stream? Audio,
    long? TelegramChatId = null) : ICommand<SupportIntakeView>;

/// <summary>
/// Валидатор команды <see cref="AcceptSupportIntakeCommand"/> (<c>Singleton</c>).
/// </summary>
public sealed class AcceptSupportIntakeCommandValidator : AbstractValidator<AcceptSupportIntakeCommand>
{
    /// <summary>
    /// Проверяет автора, ключ идемпотентности, тему и наличие ровно одного источника содержимого (текст или аудио).
    /// </summary>
    public AcceptSupportIntakeCommandValidator()
    {
        RuleFor(x => x.AuthorId).NotEmpty();
        RuleFor(x => x.SourceKey)
            .Must(k => !string.IsNullOrWhiteSpace(k) && k.Trim().Length <= 128)
            .WithErrorCode("invalid_source_key")
            .WithMessage("Ключ источника должен содержать от 1 до 128 символов");
        RuleFor(x => x.Subject)
            .Must(s => !string.IsNullOrWhiteSpace(s) && s.Trim().Length <= TicketSubject.MaxLength)
            .WithErrorCode("invalid_subject")
            .WithMessage("Тема обращения должна содержать от 1 до 200 символов");
        RuleFor(x => x)
            .Must(x => (!string.IsNullOrWhiteSpace(x.Text)) ^ (x.Audio is not null))
            .WithErrorCode("invalid_intake_payload")
            .WithMessage("Передайте либо текст обращения, либо аудиофайл");
    }
}

/// <summary>
/// Обработчик команды <see cref="AcceptSupportIntakeCommand"/>.
/// </summary>
/// <param name="intake">Шлюз приёма обращений.</param>
public sealed class AcceptSupportIntakeCommandHandler(ISupportIntake intake)
    : ICommandHandler<AcceptSupportIntakeCommand, SupportIntakeView>
{
    /// <inheritdoc />
    public async Task<Result<SupportIntakeView, DomainError>> Handle(
        AcceptSupportIntakeCommand command,
        CancellationToken cancellationToken)
    {
        var accepted = await intake.AcceptAsync(
            command.AuthorId,
            command.SourceKey,
            command.Subject,
            command.Text,
            command.Audio,
            cancellationToken,
            command.TelegramChatId);

        return accepted is null
            ? Result.Failure<SupportIntakeView, DomainError>(SupportApplicationErrors.IntakeRejected())
            : Result.Success<SupportIntakeView, DomainError>(accepted);
    }
}

/// <summary>
/// Запрос состояния заявки приёма обращения (intake) для её автора.
/// </summary>
/// <param name="IntakeId">Идентификатор заявки приёма.</param>
/// <param name="AuthorId">Идентификатор автора заявки.</param>
public sealed record GetSupportIntakeQuery(Guid IntakeId, Guid AuthorId) : IQuery<SupportIntakeView>;

/// <summary>
/// Валидатор запроса <see cref="GetSupportIntakeQuery"/> (<c>Singleton</c>).
/// </summary>
public sealed class GetSupportIntakeQueryValidator : AbstractValidator<GetSupportIntakeQuery>
{
    /// <summary>
    /// Проверяет непустые идентификаторы заявки и автора.
    /// </summary>
    public GetSupportIntakeQueryValidator()
    {
        RuleFor(x => x.IntakeId).NotEmpty();
        RuleFor(x => x.AuthorId).NotEmpty();
    }
}

/// <summary>
/// Обработчик запроса <see cref="GetSupportIntakeQuery"/>.
/// </summary>
/// <param name="intake">Шлюз приёма обращений.</param>
public sealed class GetSupportIntakeQueryHandler(ISupportIntake intake)
    : IQueryHandler<GetSupportIntakeQuery, SupportIntakeView>
{
    /// <inheritdoc />
    public async Task<Result<SupportIntakeView, DomainError>> Handle(
        GetSupportIntakeQuery query,
        CancellationToken cancellationToken)
    {
        var view = await intake.ReadAsync(query.IntakeId, query.AuthorId, cancellationToken);
        return view is null
            ? Result.Failure<SupportIntakeView, DomainError>(SupportApplicationErrors.IntakeNotFound())
            : Result.Success<SupportIntakeView, DomainError>(view);
    }
}
