using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Order.Host.Migrator;

/// <summary>
/// Параметры консольного хоста миграций БД микросервиса Order (<c>Host.Migrator</c>).
/// </summary>
public sealed class OrderMigratorOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "OrderMigrator";

    /// <summary>
    /// Строка подключения PostgreSQL для схемы состояния саги (<c>order_saga</c>); не подлежит логированию.
    /// </summary>
    [Required]
    public string SagaConnectionString
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Путь к SQL-скрипту инициализации основной схемы Order (<c>001_initial.sql</c>).
    /// </summary>
    [Required]
    public string InitialScriptPath
    {
        get;
        set;
    } = "Migrations/001_initial.sql";

    /// <summary>
    /// Таймаут выполнения SQL-команд миграции в секундах.
    /// </summary>
    [Range(1, 600)]
    public int CommandTimeoutSeconds
    {
        get;
        set;
    } = 60;
}
