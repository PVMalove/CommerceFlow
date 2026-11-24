namespace ProductsFlow.Order.Domain.Entities;

/// <summary>
/// Строка корзины с количеством, блокировкой заказа и причиной недоступности.
/// </summary>
public sealed class CartLine
{
    internal CartLine(Guid id, Guid productId, int quantity, DateTimeOffset addedAt, string? unavailableReason = null)
    {
        Id = id;
        ProductId = productId;
        Quantity = quantity;
        AddedAt = addedAt;
        UnavailableReason = unavailableReason;
    }

    /// <summary>
    /// Идентификатор строки корзины.
    /// </summary>
    public Guid Id
    {
        get;
    }

    /// <summary>
    /// Идентификатор товара.
    /// </summary>
    public Guid ProductId
    {
        get;
    }

    /// <summary>
    /// Количество единиц товара.
    /// </summary>
    public int Quantity
    {
        get;
        internal set;
    }

    /// <summary>
    /// Время добавления строки в корзину.
    /// </summary>
    public DateTimeOffset AddedAt
    {
        get;
    }

    /// <summary>
    /// Заказ, закрепивший строку; <c>null</c> означает свободную строку.
    /// </summary>
    public Guid? LockedByOrderId
    {
        get;
        internal set;
    }

    /// <summary>
    /// Причина недоступности товара; <c>null</c>, если причина не установлена.
    /// </summary>
    public string? UnavailableReason
    {
        get;
        internal set;
    }
}
