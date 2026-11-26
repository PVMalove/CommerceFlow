using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Catalog.Persistence.SqlServer;

/// <summary>
/// Параметры хранилища MS SQL Server для микросервиса Catalog.
/// </summary>
public sealed class CatalogSqlServerOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "CatalogSqlServer";

    /// <summary>
    /// Строка подключения к отдельной базе MS SQL Server сервиса Catalog; не подлежит логированию.
    /// </summary>
    [Required]
    public string ConnectionString
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Таймаут команд EF Core в секундах.
    /// </summary>
    [Range(1, 300)]
    public int CommandTimeoutSeconds
    {
        get;
        set;
    } = 30;
}
