using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Domain.Errors;

namespace ProductsFlow.Order.Domain.ValueObjects;

/// <summary>
/// Строго типизированный идентификатор серверной корзины (16 байт inline/на стеке).
/// </summary>
public readonly record struct CartId : IComparable<CartId>, IComparable
{
    private CartId(Guid value)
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
    /// Признак неинициализированного пустого идентификатора (<c>default(CartId)</c>).
    /// </summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <summary>
    /// Генерирует новый уникальный идентификатор корзины.
    /// </summary>
    /// <returns>Непустой <see cref="CartId"/>.</returns>
    public static CartId NewId() => new(Guid.NewGuid());

    /// <summary>
    /// Создаёт идентификатор корзины из <see cref="Guid"/> с проверкой на пустое значение.
    /// </summary>
    /// <param name="value">Идентификатор корзины.</param>
    /// <returns>Валидный <see cref="CartId"/> либо ошибка <c>invalid_cart_id</c>.</returns>
    public static Result<CartId, DomainError> Create(Guid value) =>
        value == Guid.Empty
            ? Result.Failure<CartId, DomainError>(CartErrors.InvalidCartId())
            : Result.Success<CartId, DomainError>(new CartId(value));

    /// <inheritdoc/>
    public int CompareTo(CartId other) => Value.CompareTo(other.Value);

    /// <inheritdoc/>
    public int CompareTo(object? obj) => obj is CartId other ? CompareTo(other) : 1;

    /// <inheritdoc/>
    public override string ToString() => Value.ToString("D");
}
