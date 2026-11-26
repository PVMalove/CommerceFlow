using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Domain.ValueObjects;

/// <summary>
/// Строготипизированный идентификатор долговечной операции жизненного цикла Identity (деактивация, реактивация, сверка).
/// </summary>
/// <param name="Value">Ненулевой UUID операции.</param>
public readonly record struct OperationId(Guid Value)
{
    /// <summary>
    /// Создаёт новый уникальный идентификатор операции.
    /// </summary>
    /// <returns>Новый <see cref="OperationId"/>.</returns>
    public static OperationId New() => new(Guid.NewGuid());

    /// <summary>
    /// Проверяет непустой UUID и создаёт <see cref="OperationId"/>.
    /// </summary>
    /// <param name="value">Кандидат UUID операции.</param>
    /// <returns>Успешный <see cref="OperationId"/> либо ошибка валидации.</returns>
    public static Result<OperationId, DomainError> Create(Guid value) =>
        value == Guid.Empty
            ? Result.Failure<OperationId, DomainError>(DomainError.Validation("invalid_operation_id", "Идентификатор операции не может быть пустым", "operation_id"))
            : Result.Success<OperationId, DomainError>(new OperationId(value));

    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}
