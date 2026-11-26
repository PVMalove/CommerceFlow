using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Domain.Errors;

namespace ProductsFlow.Order.Domain.ValueObjects;

/// <summary>
/// Строго типизированный идентификатор строки заказа.
/// </summary>
public readonly record struct OrderLineId : IComparable<OrderLineId>, IComparable
{
    private OrderLineId(Guid value)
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
    /// Признак неинициализированного пустого идентификатора (<c>default(OrderLineId)</c>).
    /// </summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <summary>
    /// Генерирует новый уникальный идентификатор строки заказа.
    /// </summary>
    /// <returns>Непустой <see cref="OrderLineId"/>.</returns>
    public static OrderLineId NewId() => new(Guid.NewGuid());

    /// <summary>
    /// Создаёт идентификатор строки заказа из <see cref="Guid"/> с проверкой на пустое значение.
    /// </summary>
    /// <param name="value">Идентификатор строки заказа.</param>
    /// <returns>Валидный <see cref="OrderLineId"/> либо ошибка <c>invalid_order_line_id</c>.</returns>
    public static Result<OrderLineId, DomainError> Create(Guid value) =>
        value == Guid.Empty
            ? Result.Failure<OrderLineId, DomainError>(OrderErrors.InvalidOrderLineId())
            : Result.Success<OrderLineId, DomainError>(new OrderLineId(value));

    /// <inheritdoc/>
    public int CompareTo(OrderLineId other) => Value.CompareTo(other.Value);

    /// <inheritdoc/>
    public int CompareTo(object? obj) => obj is OrderLineId other ? CompareTo(other) : 1;

    /// <inheritdoc/>
    public override string ToString() => Value.ToString("D");
}
