namespace ProductsFlow.Inventory.Infrastructure.Persistence.Models;

/// <summary>
/// Сохранённые поля InventoryAuditRow; доменные операции выполняются агрегатом.
/// </summary>
internal sealed class InventoryAuditRow
{
    /// <summary>
    /// Идентификатор записи аудита.
    /// </summary>
    public long Id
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
    /// Инициатор изменения либо <c>null</c>.
    /// </summary>
    public string? ActorUserId
    {
        get;
        set;
    }

    /// <summary>
    /// Имя операции.
    /// </summary>
    public string Action
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Описание корректировки.
    /// </summary>
    public string Description
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Время аудита в UTC без метки часового пояса для совместимости с прежней схемой.
    /// </summary>
    public DateTime CreatedAt
    {
        get;
        set;
    }
}
