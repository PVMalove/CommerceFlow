namespace ProductsFlow.Persistence.Postgres.EntityFramework.Models;

/// <summary>
/// Сохранённые поля EventOutboxRow; доменные операции выполняются агрегатом.
/// </summary>
internal sealed class EventOutboxRow
{
    /// <summary>
    /// Последовательный идентификатор события.
    /// </summary>
    public long Id
    {
        get;
        set;
    }

    /// <summary>
    /// Имя агрегата.
    /// </summary>
    public string AggregateType
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Идентификатор агрегата.
    /// </summary>
    public Guid AggregateId
    {
        get;
        set;
    }

    /// <summary>
    /// Версионированный тип события.
    /// </summary>
    public string EventType
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// JSON полезной нагрузки.
    /// </summary>
    public string Payload
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Время возникновения события UTC.
    /// </summary>
    public DateTimeOffset OccurredAt
    {
        get;
        set;
    }

    /// <summary>
    /// Время подтверждения отправки либо null.
    /// </summary>
    public DateTimeOffset? PublishedAt
    {
        get;
        set;
    }

    /// <summary>
    /// Число неуспешных отправок.
    /// </summary>
    public int Attempts
    {
        get;
        set;
    }

    /// <summary>
    /// Срок следующей попытки либо null.
    /// </summary>
    public DateTimeOffset? NextAttemptAt
    {
        get;
        set;
    }

    /// <summary>
    /// Контекст трассировки либо null.
    /// </summary>
    public string? TraceContext
    {
        get;
        set;
    }

    /// <summary>
    /// Идентификатор активной аренды пакета публикации либо null.
    /// </summary>
    public Guid? LeaseId
    {
        get;
        set;
    }
}
