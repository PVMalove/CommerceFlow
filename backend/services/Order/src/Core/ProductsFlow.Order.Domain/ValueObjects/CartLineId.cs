using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Domain.Errors;

namespace ProductsFlow.Order.Domain.ValueObjects;

/// <summary>
/// Строго типизированный идентификатор строки корзины.
/// </summary>
public readonly record struct CartLineId : IComparable<CartLineId>, IComparable
{
    private CartLineId(Guid value)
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
    /// Признак неинициализированного пустого идентификатора (<c>default(CartLineId)</c>).
    /// </summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <summary>
    /// Генерирует новый уникальный идентификатор строки корзины.
    /// </summary>
    /// <returns>Непустой <see cref="CartLineId"/>.</returns>
    public static CartLineId NewId() => new(Guid.NewGuid());

    /// <summary>
    /// Создаёт идентификатор строки корзины из <see cref="Guid"/> с проверкой на пустое значение.
    /// </summary>
    /// <param name="value">Идентификатор строки корзины.</param>
    /// <returns>Валидный <see cref="CartLineId"/> либо ошибка <c>invalid_cart_line_id</c>.</returns>
    public static Result<CartLineId, DomainError> Create(Guid value) =>
        value == Guid.Empty
            ? Result.Failure<CartLineId, DomainError>(CartErrors.InvalidCartLineId())
            : Result.Success<CartLineId, DomainError>(new CartLineId(value));

    /// <inheritdoc/>
    public int CompareTo(CartLineId other) => Value.CompareTo(other.Value);

    /// <inheritdoc/>
    public int CompareTo(object? obj) => obj is CartLineId other ? CompareTo(other) : 1;

    /// <inheritdoc/>
    public override string ToString() => Value.ToString("D");
}
