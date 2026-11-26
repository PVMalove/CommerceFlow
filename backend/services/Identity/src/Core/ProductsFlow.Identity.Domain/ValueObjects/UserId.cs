using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Domain.ValueObjects;

/// <summary>
/// Строготипизированный идентификатор учётной записи пользователя Identity.
/// </summary>
/// <param name="Value">Ненулевой UUID пользователя.</param>
public readonly record struct UserId(Guid Value)
{
    /// <summary>
    /// Создаёт новый уникальный идентификатор пользователя.
    /// </summary>
    /// <returns>Новый <see cref="UserId"/>.</returns>
    public static UserId New() => new(Guid.NewGuid());

    /// <summary>
    /// Проверяет непустой UUID и создаёт <see cref="UserId"/>.
    /// </summary>
    /// <param name="value">Кандидат UUID пользователя.</param>
    /// <returns>Успешный <see cref="UserId"/> либо ошибка валидации.</returns>
    public static Result<UserId, DomainError> Create(Guid value) =>
        value == Guid.Empty
            ? Result.Failure<UserId, DomainError>(DomainError.Validation("invalid_user_id", "Идентификатор пользователя не может быть пустым", "user_id"))
            : Result.Success<UserId, DomainError>(new UserId(value));

    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}
