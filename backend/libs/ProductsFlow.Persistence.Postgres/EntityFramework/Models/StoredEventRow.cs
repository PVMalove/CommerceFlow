namespace ProductsFlow.Persistence.Postgres.EntityFramework.Models;

/// <summary>
/// Хранит неизменяемую запись истории агрегата, независимую от жизненного цикла проекции.
/// </summary>
internal sealed class StoredEventRow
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
    /// Последовательный номер события внутри потока, начиная с 1.
    /// </summary>
    public long Version
    {
        get;
        set;
    }

    /// <summary>
    /// Уникальный идентификатор события в базе сервиса.
    /// </summary>
    public Guid EventId
    {
        get;
        set;
    }

    /// <summary>
    /// Стабильное имя события с версией схемы.
    /// </summary>
    public string EventType
    {
        get;
        set;
    } = "";

    /// <summary>
    /// JSON-объект данных события.
    /// </summary>
    public string Data
    {
        get;
        set;
    } = "";

    /// <summary>
    /// Момент возникновения события в UTC.
    /// </summary>
    public DateTimeOffset OccurredAt
    {
        get;
        set;
    }

    /// <summary>
    /// Проверенный инициатор либо <c>null</c>.
    /// </summary>
    public Guid? ActorId
    {
        get;
        set;
    }

    /// <summary>
    /// Разрешённый контекст трассировки либо <c>null</c>.
    /// </summary>
    public string? TraceContext
    {
        get;
        set;
    }
}
