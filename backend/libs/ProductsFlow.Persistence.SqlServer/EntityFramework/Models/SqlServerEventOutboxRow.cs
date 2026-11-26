namespace ProductsFlow.Persistence.SqlServer.EntityFramework.Models;

/// <summary>
/// Запись таблицы Transactional Outbox в MS SQL Server (<c>dbo.outbox_messages</c>).
/// </summary>
public sealed class SqlServerEventOutboxRow
{
    /// <summary>
    /// Монотонный автоинкрементный идентификатор сообщения outbox.
    /// </summary>
    public long Id
    {
        get;
        set;
    }

    /// <summary>
    /// Имя типа агрегата-источника.
    /// </summary>
    public string AggregateType
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Идентификатор агрегата-источника.
    /// </summary>
    public Guid AggregateId
    {
        get;
        set;
    }

    /// <summary>
    /// Имя типа интеграционного события.
    /// </summary>
    public string EventType
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// JSON-нагрузка интеграционного события (<c>ISJSON(payload) = 1</c>).
    /// </summary>
    public string Payload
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
    /// Время успешной публикации в брокер либо <c>null</c> для ожидающих отправки записей.
    /// </summary>
    public DateTimeOffset? PublishedAt
    {
        get;
        set;
    }

    /// <summary>
    /// Количество выполненных попыток публикации.
    /// </summary>
    public int Attempts
    {
        get;
        set;
    }

    /// <summary>
    /// Время следующей запланированной попытки либо <c>null</c>.
    /// </summary>
    public DateTimeOffset? NextAttemptAt
    {
        get;
        set;
    }

    /// <summary>Уникальный токен текущей аренды записи.</summary>
    public Guid? LeaseId
    {
        get;
        set;
    }

    /// <summary>
    /// Контекст трассировки W3C либо <c>null</c>.
    /// </summary>
    public string? TraceContext
    {
        get;
        set;
    }
}
