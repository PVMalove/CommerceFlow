using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Persistence.SqlServer.Configuration;

/// <summary>
/// Параметры подключения и повторных попыток для хранилищ MS SQL Server платформы ProductsFlow.
/// </summary>
public sealed class SqlServerPersistenceOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "SqlServer";

    /// <summary>
    /// Таймаут выполнения SQL-команды в секундах.
    /// </summary>
    [Range(1, 300)]
    public int CommandTimeoutSeconds
    {
        get;
        init;
    } = 30;

    /// <summary>
    /// Максимальное число повторов при временных сбоях MS SQL Server.
    /// </summary>
    [Range(0, 10)]
    public int MaxRetryCount
    {
        get;
        init;
    } = 3;

    /// <summary>
    /// Максимальная задержка между повторами в секундах.
    /// </summary>
    [Range(1, 60)]
    public int MaxRetryDelaySeconds
    {
        get;
        init;
    } = 10;
}
