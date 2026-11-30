namespace ProductsFlow.Inventory.Infrastructure.Persistence.Models;

/// <summary>
/// Сохранённые поля ReservationRow; доменные операции выполняются агрегатом.
/// </summary>
internal sealed class ReservationRow
{
    /// <summary>
    /// Идентификатор заказа.
    /// </summary>
    public Guid OrderId
    {
        get;
        set;
    }

    /// <summary>
    /// Сохранённый статус резерва.
    /// </summary>
    public string Status
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Срок действия резерва UTC.
    /// </summary>
    public DateTimeOffset ExpiresAt
    {
        get;
        set;
    }

    /// <summary>
    /// Время создания UTC.
    /// </summary>
    public DateTimeOffset CreatedAt
    {
        get;
        set;
    }

    /// <summary>
    /// Монотонная версия строки резерва для детерминированного порядка проекций Read-Model.
    /// </summary>
    public long Version
    {
        get;
        set;
    } = 1;
}
