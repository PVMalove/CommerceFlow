using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Domain.Errors;

namespace ProductsFlow.Order.Domain.ValueObjects;

/// <summary>
/// Строго типизированный идентификатор покупателя (владельца корзины и заказа).
/// </summary>
public readonly record struct CustomerId : IComparable<CustomerId>, IComparable
{
    private CustomerId(Guid value)
    {
        Value = value;
    }

    /// <summary>
    /// Базовое значение <see cref="Guid"/>.
    /// </summary>
    public Guid Value
    {
        get;
    }

    /// <summary>
    /// Признак неинициализированного пустого идентификатора (<c>default(CustomerId)</c>).
    /// </summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <summary>
    /// Создаёт идентификатор покупателя из <see cref="Guid"/> с проверкой на пустое значение.
    /// </summary>
    /// <param name="value">Идентификатор покупателя.</param>
    /// <returns>Валидный <see cref="CustomerId"/> либо ошибка <c>invalid_customer_id</c>.</returns>
    public static Result<CustomerId, DomainError> Create(Guid value) =>
        value == Guid.Empty
            ? Result.Failure<CustomerId, DomainError>(OrderErrors.InvalidCustomerId())
            : Result.Success<CustomerId, DomainError>(new CustomerId(value));

    /// <inheritdoc/>
    public int CompareTo(CustomerId other) => Value.CompareTo(other.Value);

    /// <inheritdoc/>
    public int CompareTo(object? obj) => obj is CustomerId other ? CompareTo(other) : 1;

    /// <inheritdoc/>
    public override string ToString() => Value.ToString("D");
}
