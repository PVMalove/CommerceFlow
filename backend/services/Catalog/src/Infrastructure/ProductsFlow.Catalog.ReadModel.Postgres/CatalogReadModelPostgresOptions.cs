using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Catalog.ReadModel.Postgres;

/// <summary>
/// Параметры подключения к выделенной кросс-сервисной PostgreSQL Read-Model БД
/// (сборная витрина <c>Catalog + Identity + Inventory + Order</c>, 0 HTTP-запросов на чтении).
/// </summary>
public sealed class CatalogReadModelPostgresOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "CatalogReadModelPostgres";

    /// <summary>
    /// Строка подключения к выделенной PostgreSQL Read-Model БД; не подлежит логированию.
    /// </summary>
    [Required]
    public string ConnectionString
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Таймаут SQL-команд чтения и проекции в секундах.
    /// </summary>
    [Range(1, 120)]
    public int CommandTimeoutSeconds
    {
        get;
        set;
    } = 15;
}
