using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Domain.ValueObjects;

/// <summary>
/// Строго типизированный идентификатор владельца товара (исключает путаницу с <see cref="ProductId"/>).
/// </summary>
public readonly record struct OwnerId : IComparable<OwnerId>, IComparable
{
    private OwnerId(Guid value)
    {
        Value = value;
    }

    /// <summary>
    /// Базовое значение <see cref="Guid"/> пользователя из сервиса Identity.
    /// </summary>
    public Guid Value
    {
        get;
    }

    /// <summary>
    /// Признак неинициализированного пустого идентификатора владельца.
    /// </summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <summary>
    /// Создаёт идентификатор владельца с проверкой на <see cref="Guid.Empty"/>.
    /// </summary>
    /// <param name="value">Идентификатор пользователя.</param>
    /// <returns>Валидный <see cref="OwnerId"/> либо ошибка валидации.</returns>
    public static Result<OwnerId, DomainError> Create(Guid value)
    {
        if (value == Guid.Empty)
        {
            return Result.Failure<OwnerId, DomainError>(ProductErrors.InvalidOwnerId());
        }

        return Result.Success<OwnerId, DomainError>(new OwnerId(value));
    }

    /// <inheritdoc/>
    public int CompareTo(OwnerId other)
    {
        return Value.CompareTo(other.Value);
    }

    /// <inheritdoc/>
    public int CompareTo(object? obj)
    {
        return obj is OwnerId other ? CompareTo(other) : 1;
    }

    /// <inheritdoc/>
    public override string ToString()
    {
        return Value.ToString();
    }
}
