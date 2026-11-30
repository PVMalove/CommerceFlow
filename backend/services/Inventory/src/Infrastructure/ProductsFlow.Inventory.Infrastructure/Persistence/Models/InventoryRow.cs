namespace ProductsFlow.Inventory.Infrastructure.Persistence.Models;

/// <summary>
/// Сохранённые поля InventoryRow; доменные операции выполняются агрегатом.
/// </summary>
internal sealed class InventoryRow
{
    /// <summary>
    /// Идентификатор товара.
    /// </summary>
    public Guid ProductId
    {
        get;
        set;
    }

    /// <summary>
    /// Общий остаток в единицах.
    /// </summary>
    public int Quantity
    {
        get;
        set;
    }

    /// <summary>
    /// Зарезервированное количество единиц.
    /// </summary>
    public int Reserved
    {
        get;
        set;
    }

    /// <summary>
    /// Монотонная версия строки остатка для детерминированного порядка проекций Read-Model.
    /// </summary>
    public long Version
    {
        get;
        set;
    } = 1;
}
