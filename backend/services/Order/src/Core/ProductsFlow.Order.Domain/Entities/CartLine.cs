using CSharpFunctionalExtensions;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Entities;

/// <summary>
/// Дочерняя сущность строки серверной корзины с количеством, блокировкой активным заказом и причиной недоступности.
/// </summary>
public sealed class CartLine : Entity<CartLineId>
{
    internal CartLine(
        CartLineId id,
        ProductId productId,
        LineQuantity quantity,
        DateTimeOffset addedAtUtc,
        string? unavailableReason = null)
        : base(id)
    {
        ProductId = productId;
        Quantity = quantity;
        AddedAtUtc = addedAtUtc.ToUniversalTime();
        UnavailableReason = unavailableReason;
    }

    /// <summary>
    /// Строго типизированный идентификатор товара.
    /// </summary>
    public ProductId ProductId
    {
        get;
    }

    /// <summary>
    /// Положительное количество единиц товара в строке.
    /// </summary>
    public LineQuantity Quantity
    {
        get;
        internal set;
    }

    /// <summary>
    /// Время добавления строки в корзину в UTC.
    /// </summary>
    public DateTimeOffset AddedAtUtc
    {
        get;
    }

    /// <summary>
    /// Идентификатор заказа, закрепившего строку на время оформления; <c>null</c> означает свободную строку.
    /// </summary>
    public OrderId? LockedByOrderId
    {
        get;
        internal set;
    }

    /// <summary>
    /// Причина недоступности товара после частичного резервирования или возврата; <c>null</c>, если товар доступен.
    /// </summary>
    public string? UnavailableReason
    {
        get;
        internal set;
    }
}
