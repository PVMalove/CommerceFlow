using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Domain.Errors;

namespace ProductsFlow.Order.Domain.ValueObjects;

/// <summary>
/// Строго типизированный идентификатор заказа (16 байт inline/на стеке, без аллокаций в куче).
/// </summary>
public readonly record struct OrderId : IComparable<OrderId>, IComparable
{
    private OrderId(Guid value)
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
    /// Признак неинициализированного пустого идентификатора (<c>default(OrderId)</c>).
    /// </summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <summary>
    /// Генерирует новый уникальный идентификатор заказа.
    /// </summary>
    /// <returns>Непустой <see cref="OrderId"/>.</returns>
    public static OrderId NewId() => new(Guid.NewGuid());

    /// <summary>
    /// Создаёт идентификатор заказа из <see cref="Guid"/> с проверкой на пустое значение.
    /// </summary>
    /// <param name="value">Идентификатор заказа.</param>
    /// <returns>Валидный <see cref="OrderId"/> либо ошибка <c>invalid_order_id</c>.</returns>
    public static Result<OrderId, DomainError> Create(Guid value) =>
        value == Guid.Empty
            ? Result.Failure<OrderId, DomainError>(OrderErrors.InvalidOrderId())
            : Result.Success<OrderId, DomainError>(new OrderId(value));

    /// <inheritdoc/>
    public int CompareTo(OrderId other) => Value.CompareTo(other.Value);

    /// <inheritdoc/>
    public int CompareTo(object? obj) => obj is OrderId other ? CompareTo(other) : 1;

    /// <inheritdoc/>
    public override string ToString() => Value.ToString("D");
}
