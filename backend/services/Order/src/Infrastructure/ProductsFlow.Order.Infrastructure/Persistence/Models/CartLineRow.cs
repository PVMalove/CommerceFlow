namespace ProductsFlow.Order.Infrastructure.Persistence.Models;

internal sealed class CartLineRow
{
    /// <summary>
    /// Идентификатор записи.
    /// </summary>
    public Guid Id
    {
        get;
        set;
    }

    /// <summary>
    /// Идентификатор корзины.
    /// </summary>
    public Guid CartId
    {
        get;
        set;
    }

    /// <summary>
    /// Идентификатор товара.
    /// </summary>
    public Guid ProductId
    {
        get;
        set;
    }

    /// <summary>
    /// Количество единиц товара.
    /// </summary>
    public int Quantity
    {
        get;
        set;
    }

    /// <summary>
    /// Время добавления строки в корзину.
    /// </summary>
    public DateTimeOffset AddedAt
    {
        get;
        set;
    }

    /// <summary>
    /// Заказ, закрепивший строку; <c>null</c> означает свободную строку.
    /// </summary>
    public Guid? LockedByOrderId
    {
        get;
        set;
    }

    /// <summary>
    /// Причина недоступности товара; <c>null</c>, если причина не установлена.
    /// </summary>
    public string? UnavailableReason
    {
        get;
        set;
    }
}
