namespace ProductsFlow.Catalog.Infrastructure.Persistence.Models;

/// <summary>
/// Запись inbox потребителя пользовательских событий Identity.
/// </summary>
internal sealed class ProcessedIdentityEventRow
{
    /// <summary>
    /// Положительный номер outbox Identity; ключ дедупликации.
    /// </summary>
    public long MessageId
    {
        get;
        set;
    }

    /// <summary>
    /// Версионированный тип обработанного события.
    /// </summary>
    public string EventType
    {
        get;
        set;
    } = "";

    /// <summary>
    /// Время обработки в UTC.
    /// </summary>
    public DateTimeOffset ProcessedAt
    {
        get;
        set;
    }

    /// <summary>
    /// Контекст трассировки либо <c>null</c>; тело события не сохраняется.
    /// </summary>
    public string? TraceContext
    {
        get;
        set;
    }
}
