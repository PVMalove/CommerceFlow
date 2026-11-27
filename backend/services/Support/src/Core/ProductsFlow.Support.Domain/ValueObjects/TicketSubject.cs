using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Support.Domain.Errors;

namespace ProductsFlow.Support.Domain.ValueObjects;

/// <summary>
/// Объект-значение темы обращения с ограничением длины 1..200 символов после обрезки крайних пробелов.
/// </summary>
public sealed record TicketSubject
{
    /// <summary>
    /// Максимально допустимая длина темы обращения.
    /// </summary>
    public const int MaxLength = 200;

    /// <summary>
    /// Нормализованный текст темы.
    /// </summary>
    public string Value { get; }

    private TicketSubject(string value) => Value = value;

    /// <summary>
    /// Создаёт валидированную тему обращения.
    /// </summary>
    /// <param name="value">Исходная строка темы.</param>
    /// <returns>Валидный <see cref="TicketSubject"/> либо ошибка валидации <c>invalid_subject</c>.</returns>
    public static Result<TicketSubject, DomainError> Create(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length is 0 or > MaxLength
            ? Result.Failure<TicketSubject, DomainError>(SupportErrors.InvalidSubject())
            : Result.Success<TicketSubject, DomainError>(new TicketSubject(trimmed));
    }

    /// <inheritdoc />
    public override string ToString() => Value;
}
