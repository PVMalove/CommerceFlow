using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Domain.Errors;

namespace ProductsFlow.Order.Domain.ValueObjects;

/// <summary>
/// Строго типизированный идентификатор товара в контексте домена Order.
/// </summary>
public readonly record struct ProductId : IComparable<ProductId>, IComparable
{
    private ProductId(Guid value)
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
    /// Признак неинициализированного пустого идентификатора (<c>default(ProductId)</c>).
    /// </summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <summary>
    /// Создаёт идентификатор товара из <see cref="Guid"/> с проверкой на пустое значение.
    /// </summary>
    /// <param name="value">Идентификатор товара.</param>
    /// <returns>Валидный <see cref="ProductId"/> либо ошибка <c>invalid_product_id</c>.</returns>
    public static Result<ProductId, DomainError> Create(Guid value) =>
        value == Guid.Empty
            ? Result.Failure<ProductId, DomainError>(OrderErrors.InvalidProductId())
            : Result.Success<ProductId, DomainError>(new ProductId(value));

    /// <inheritdoc/>
    public int CompareTo(ProductId other) => Value.CompareTo(other.Value);

    /// <inheritdoc/>
    public int CompareTo(object? obj) => obj is ProductId other ? CompareTo(other) : 1;

    /// <inheritdoc/>
    public override string ToString() => Value.ToString("D");
}
