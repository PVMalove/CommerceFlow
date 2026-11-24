namespace ProductsFlow.Order.Infrastructure.Persistence.Models;

internal sealed class OrderLineRow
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
    /// Идентификатор заказа.
    /// </summary>
    public Guid OrderId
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
    /// Снимок цены единицы товара в копейках.
    /// </summary>
    public int UnitPriceKopecks
    {
        get;
        set;
    }
}
