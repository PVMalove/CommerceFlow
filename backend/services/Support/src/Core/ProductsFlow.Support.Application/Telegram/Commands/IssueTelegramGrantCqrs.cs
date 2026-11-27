using CSharpFunctionalExtensions;
using FluentValidation;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Support.Application.Errors;

namespace ProductsFlow.Support.Application.Telegram.Commands;

/// <summary>
/// Команда выдачи короткоживущего одноразового кода привязки пользователя к Telegram-боту Support.
/// </summary>
/// <param name="AuthorId">Идентификатор авторизованного пользователя.</param>
public sealed record IssueTelegramGrantCommand(Guid AuthorId) : ICommand<string>;

/// <summary>
/// Валидатор команды <see cref="IssueTelegramGrantCommand"/> (<c>Singleton</c>).
/// </summary>
public sealed class IssueTelegramGrantCommandValidator : AbstractValidator<IssueTelegramGrantCommand>
{
    /// <summary>
    /// Проверяет непустой идентификатор пользователя.
    /// </summary>
    public IssueTelegramGrantCommandValidator()
    {
        RuleFor(x => x.AuthorId).NotEmpty();
    }
}

/// <summary>
/// Обработчик команды <see cref="IssueTelegramGrantCommand"/>.
/// </summary>
/// <param name="grants">Хранилище одноразовых Telegram-кодов.</param>
public sealed class IssueTelegramGrantCommandHandler(ISupportTelegramGrants grants)
    : ICommandHandler<IssueTelegramGrantCommand, string>
{
    /// <inheritdoc />
    public async Task<Result<string, DomainError>> Handle(
        IssueTelegramGrantCommand command,
        CancellationToken cancellationToken)
    {
        var code = await grants.IssueAsync(command.AuthorId, cancellationToken);
        return string.IsNullOrWhiteSpace(code)
            ? Result.Failure<string, DomainError>(SupportApplicationErrors.TelegramGrantUnavailable())
            : Result.Success<string, DomainError>(code);
    }
}
