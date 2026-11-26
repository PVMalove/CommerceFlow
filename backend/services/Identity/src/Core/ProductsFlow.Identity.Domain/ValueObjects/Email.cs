using System.Text.RegularExpressions;
using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Domain.ValueObjects;

/// <summary>
/// Проверенный адрес электронной почты.
/// </summary>
public sealed record Email
{
    private Email(string value) => Value = value;

    /// <summary>
    /// Адрес электронной почты, прошедший проверку формата.
    /// </summary>
    public string Value
    {
        get;
    }

    /// <summary>
    /// Проверяет формат электронной почты и создаёт объект-значение при успехе.
    /// </summary>
    /// <param name="value">Адрес электронной почты без пробелов в формате имени, домена и зоны.</param>
    /// <returns>Успешное значение либо доменная ошибка.</returns>
    public static Result<Email, DomainError> Create(string value) =>
        Regex.IsMatch(value, @"\A[^@\s]+@[^@\s]+\.[^@\s]+\z")
            ? Result.Success<Email, DomainError>(new(value))
            : Result.Failure<Email, DomainError>(EmailErrors.InvalidEmail());
}
