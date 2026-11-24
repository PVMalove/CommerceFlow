using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Domain.ValueObjects;

/// <summary>
/// Строго типизированный идентификатор товара (16 байт на стеке/инлайн, без аллокации в куче).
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
    /// Признак неинициализированного пустого идентификатора.
    /// </summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <summary>
    /// Создаёт новый уникальный идентификатор товара.
    /// </summary>
    /// <returns>Непустой <see cref="ProductId"/>.</returns>
    public static ProductId NewId()
    {
        return new ProductId(Guid.NewGuid());
    }

    /// <summary>
    /// Создаёт идентификатор товара из существующего <see cref="Guid"/> с проверкой на пустое значение.
    /// </summary>
    /// <param name="value">Идентификатор товара.</param>
    /// <returns>Валидный <see cref="ProductId"/> либо ошибка валидации.</returns>
    public static Result<ProductId, DomainError> Create(Guid value)
    {
        if (value == Guid.Empty)
        {
            return Result.Failure<ProductId, DomainError>(ProductErrors.InvalidProductId());
        }

        return Result.Success<ProductId, DomainError>(new ProductId(value));
    }

    /// <inheritdoc/>
    public int CompareTo(ProductId other)
    {
        return Value.CompareTo(other.Value);
    }

    /// <inheritdoc/>
    public int CompareTo(object? obj)
    {
        return obj is ProductId other ? CompareTo(other) : 1;
    }

    /// <inheritdoc/>
    public override string ToString()
    {
        return Value.ToString();
    }
}
