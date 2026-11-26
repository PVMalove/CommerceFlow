namespace ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Models;

/// <summary>
/// Таблица идемпотентной обработки событий Identity в MS SQL Server (<c>dbo.processed_messages</c>).
/// </summary>
public sealed class SqlServerProcessedIdentityEventRow
{
    /// <summary>
    /// Идентификатор сообщения outbox из сервиса Identity.
    /// </summary>
    public long MessageId
    {
        get;
        set;
    }

    /// <summary>
    /// Тип обработанного события Identity.
    /// </summary>
    public string EventType
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Время обработки события в UTC.
    /// </summary>
    public DateTimeOffset ProcessedAt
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
