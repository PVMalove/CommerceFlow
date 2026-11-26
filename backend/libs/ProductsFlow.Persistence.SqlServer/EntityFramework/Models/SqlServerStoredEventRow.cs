namespace ProductsFlow.Persistence.SqlServer.EntityFramework.Models;

/// <summary>
/// Неизменяемая запись события потока Event Sourcing в MS SQL Server.
/// </summary>
public sealed class SqlServerStoredEventRow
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
    /// Порядковый номер события внутри потока (начиная с 1).
    /// </summary>
    public long Version
    {
        get;
        set;
    }

    /// <summary>
    /// Глобально уникальный идентификатор события.
    /// </summary>
    public Guid EventId
    {
        get;
        set;
    }

    /// <summary>
    /// Стабильное имя типа события (например, <c>product.created.v2</c>).
    /// </summary>
    public string EventType
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Сериализованная JSON-нагрузка события (ограничение <c>ISJSON(data) = 1</c>).
    /// </summary>
    public string Data
    {
        get;
        set;
    } = "{}";

    /// <summary>
    /// Момент возникновения события в UTC.
    /// </summary>
    public DateTimeOffset OccurredAt
    {
        get;
        set;
    }

    /// <summary>
    /// Идентификатор инициатора операции либо <c>null</c>.
    /// </summary>
    public Guid? ActorId
    {
        get;
        set;
    }

    /// <summary>
    /// Контекст распределённой трассировки либо <c>null</c>.
    /// </summary>
    public string? TraceContext
    {
        get;
        set;
    }
}
