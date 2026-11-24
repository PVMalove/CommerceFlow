namespace ProductsFlow.Persistence.Postgres.EntityFramework.Models;

/// <summary>
/// Хранит версию потока для атомарного сравнения при добавлении событий.
/// </summary>
internal sealed class EventStreamRow
{
    /// <summary>
    /// Стабильное имя вида агрегата.
    /// </summary>
    public string AggregateType
    {
        get;
        set;
    } = "";

    /// <summary>
    /// Идентификатор агрегата.
    /// </summary>
    public Guid AggregateId
    {
        get;
        set;
    }

    /// <summary>
    /// Номер последнего события; начальная сохранённая версия не меньше 1.
    /// </summary>
    public long Version
    {
        get;
        set;
    }
}
