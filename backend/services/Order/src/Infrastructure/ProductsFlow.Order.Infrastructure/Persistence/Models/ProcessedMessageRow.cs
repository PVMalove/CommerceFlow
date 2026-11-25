namespace ProductsFlow.Order.Infrastructure.Persistence.Models;

/// <summary>
/// Сохранённые поля ProcessedMessageRow; доменные операции выполняются агрегатом.
/// </summary>
internal sealed class ProcessedMessageRow
{
    /// <summary>
    /// Источник события с отдельной нумерацией.
    /// </summary>
    public string Source
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Положительный идентификатор события источника.
    /// </summary>
    public long MessageId
    {
        get;
        set;
    }
}
