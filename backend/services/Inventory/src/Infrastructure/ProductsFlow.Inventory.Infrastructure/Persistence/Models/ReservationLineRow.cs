namespace ProductsFlow.Inventory.Infrastructure.Persistence.Models;

/// <summary>
/// Сохранённые поля ReservationLineRow; доменные операции выполняются агрегатом.
/// </summary>
internal sealed class ReservationLineRow
{
    /// <summary>
    /// Идентификатор строки.
    /// </summary>
    public Guid Id
    {
        get;
        set;
    }

    /// <summary>
    /// Идентификатор заказа резерва.
    /// </summary>
    public Guid ReservationId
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
    /// Результат резервирования строки.
    /// </summary>
    public string Status
    {
        get;
        set;
    } = null!;
}
