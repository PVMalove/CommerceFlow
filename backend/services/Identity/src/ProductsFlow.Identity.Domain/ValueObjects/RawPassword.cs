using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Domain.ValueObjects;

/// <summary>
/// Проверенный исходный пароль; строковое представление скрывает его содержимое.
/// </summary>
public sealed class RawPassword
{
    private RawPassword(string value) => Value = value;

    /// <summary>
    /// Исходный проверенный пароль; значение нельзя журналировать.
    /// </summary>
    public string Value
    {
        get;
    }

    /// <summary>
    /// Проверяет длину, строчную букву и цифру, возвращая все нарушения правил пароля.
    /// </summary>
    /// <param name="value">Пароль: минимум 8 символов, одна строчная буква и одна цифра.</param>
    /// <returns>Успешное значение либо доменная ошибка.</returns>
    public static Result<RawPassword, DomainError> Create(string value)
    {
        var errors = new List<DomainError>();
        if (value.Length < 8)
        {
            errors.Add(RawPasswordErrors.PasswordTooShort());
        }

        if (!value.Any(char.IsLower))
        {
            errors.Add(RawPasswordErrors.PasswordMissingLowercase());
        }

        if (!value.Any(char.IsDigit))
        {
            errors.Add(RawPasswordErrors.PasswordMissingDigit());
        }

        return errors.Count == 0
            ? Result.Success<RawPassword, DomainError>(new(value))
            : Result.Failure<RawPassword, DomainError>(DomainErrorList.Of(errors));
    }

    /// <inheritdoc />
    public override string ToString() => "[REDACTED]";
}
