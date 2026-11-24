namespace ProductsFlow.Persistence.Postgres.EntityFramework.Models;

/// <summary>
/// Сохранённые поля CommandInboxRow; доменные операции выполняются агрегатом.
/// </summary>
internal sealed class CommandInboxRow
{
    /// <summary>
    /// Идентификатор команды для дедупликации.
    /// </summary>
    public Guid CommandId
    {
        get;
        set;
    }

    /// <summary>
    /// Версионированный тип команды.
    /// </summary>
    public string CommandType
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Идентификатор причины.
    /// </summary>
    public Guid CausationId
    {
        get;
        set;
    }

    /// <summary>
    /// Идентификатор процесса.
    /// </summary>
    public string CorrelationId
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Контекст трассировки либо null.
    /// </summary>
    public string? TraceContext
    {
        get;
        set;
    }
}
