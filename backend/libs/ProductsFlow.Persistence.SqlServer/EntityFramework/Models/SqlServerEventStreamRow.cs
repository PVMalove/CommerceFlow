namespace ProductsFlow.Persistence.SqlServer.EntityFramework.Models;

/// <summary>
/// Заголовок потока Event Sourcing в MS SQL Server с текущей версией для оптимистичной и пессимистичной блокировки.
/// </summary>
public sealed class SqlServerEventStreamRow
{
    /// <summary>
    /// Стабильное имя типа агрегата.
    /// </summary>
    public string AggregateType
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Идентификатор агрегата.
    /// </summary>
    public Guid AggregateId
    {
        get;
        set;
    }

    /// <summary>
    /// Последняя подтверждённая версия потока событий.
    /// </summary>
    public long Version
    {
        get;
        set;
    }
}
