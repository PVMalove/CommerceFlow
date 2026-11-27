using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Support.Domain.ValueObjects;

/// <summary>
/// Объект-значение текста сообщения обращения с ограничением длины 1..10000 символов после обрезки крайних пробелов.
/// </summary>
public sealed record TicketMessageBody
{
    /// <summary>
    /// Максимально допустимая длина текста сообщения.
    /// </summary>
    public const int MaxLength = 10_000;

    /// <summary>
    /// Нормализованный текст сообщения.
    /// </summary>
    public string Value { get; }

    private TicketMessageBody(string value) => Value = value;

    /// <summary>
    /// Создаёт валидированный текст сообщения.
    /// </summary>
    /// <param name="value">Исходный текст сообщения.</param>
    /// <param name="error">Ошибка валидации для данного контекста (<c>invalid_first_message</c> или <c>invalid_body</c>).</param>
    /// <returns>Валидный <see cref="TicketMessageBody"/> либо указанная ошибка валидации.</returns>
    public static Result<TicketMessageBody, DomainError> Create(string? value, DomainError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length is 0 or > MaxLength
            ? Result.Failure<TicketMessageBody, DomainError>(error)
            : Result.Success<TicketMessageBody, DomainError>(new TicketMessageBody(trimmed));
    }

    /// <inheritdoc />
    public override string ToString() => Value;
}
