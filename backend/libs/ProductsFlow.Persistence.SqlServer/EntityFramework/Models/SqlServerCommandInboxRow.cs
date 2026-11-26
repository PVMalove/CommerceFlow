namespace ProductsFlow.Persistence.SqlServer.EntityFramework.Models;

/// <summary>
/// Запись Transactional Inbox в MS SQL Server для дедупликации входящих команд.
/// </summary>
public sealed class SqlServerCommandInboxRow
{
    /// <summary>
    /// Идентификатор обработанного сообщения.
    /// </summary>
    public string MessageId
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Имя обработчика-потребителя.
    /// </summary>
    public string Consumer
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Время обработки сообщения в UTC.
    /// </summary>
    public DateTimeOffset ProcessedAt
    {
        get;
        set;
    }
}
