using CSharpFunctionalExtensions;
using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Domain.ValueObjects;

/// <summary>
/// Строго типизированный идентификатор товара в домене Inventory (<c>readonly record struct</c>, 0 heap-аллокаций).
/// </summary>
public readonly record struct ProductId : IComparable<ProductId>
{
    /// <summary>
    /// Внутреннее значение идентификатора.
    /// </summary>
    public Guid Value { get; }

    private ProductId(Guid value) => Value = value;

    /// <inheritdoc />
    public int CompareTo(ProductId other) => Value.CompareTo(other.Value);

    /// <summary>
    /// Генерирует новый непустой <see cref="ProductId"/>.
    /// </summary>
    /// <returns>Новый идентификатор товара.</returns>
    public static ProductId NewId() => new(Guid.NewGuid());

    /// <summary>
    /// Создаёт <see cref="ProductId"/> с проверкой на непустой <see cref="Guid"/>.
    /// </summary>
    /// <param name="value">Идентификатор товара.</param>
    /// <returns>Валидный <see cref="ProductId"/> либо ошибка валидации.</returns>
    public static Result<ProductId, DomainError> Create(Guid value) =>
        value == Guid.Empty
            ? Result.Failure<ProductId, DomainError>(InventoryErrors.InvalidProductId())
            : Result.Success<ProductId, DomainError>(new ProductId(value));

    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}
