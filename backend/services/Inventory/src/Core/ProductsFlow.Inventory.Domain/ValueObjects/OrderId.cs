using CSharpFunctionalExtensions;
using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Domain.ValueObjects;

/// <summary>
/// Строго типизированный идентификатор заказа в домене Inventory (<c>readonly record struct</c>).
/// </summary>
public readonly record struct OrderId : IComparable<OrderId>
{
    /// <summary>
    /// Внутреннее значение идентификатора заказа.
    /// </summary>
    public Guid Value { get; }

    private OrderId(Guid value) => Value = value;

    /// <inheritdoc />
    public int CompareTo(OrderId other) => Value.CompareTo(other.Value);

    /// <summary>
    /// Генерирует новый непустой <see cref="OrderId"/>.
    /// </summary>
    /// <returns>Новый идентификатор заказа.</returns>
    public static OrderId NewId() => new(Guid.NewGuid());

    /// <summary>
    /// Создаёт <see cref="OrderId"/> с проверкой на непустой <see cref="Guid"/>.
    /// </summary>
    /// <param name="value">Идентификатор заказа.</param>
    /// <returns>Валидный <see cref="OrderId"/> либо ошибка валидации.</returns>
    public static Result<OrderId, DomainError> Create(Guid value) =>
        value == Guid.Empty
            ? Result.Failure<OrderId, DomainError>(ReservationErrors.InvalidOrderId())
            : Result.Success<OrderId, DomainError>(new OrderId(value));

    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}
