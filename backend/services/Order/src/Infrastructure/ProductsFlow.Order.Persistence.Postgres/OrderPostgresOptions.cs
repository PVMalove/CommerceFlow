using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Order.Persistence.Postgres;

/// <summary>
/// Параметры подключения к базе данных PostgreSQL микросервиса Order.
/// </summary>
public sealed class OrderPostgresOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "OrderPostgres";

    /// <summary>
    /// Строка подключения к базе данных PostgreSQL сервиса Order; не подлежит логированию.
    /// </summary>
    [Required]
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>
    /// Таймаут выполнения команд PostgreSQL в секундах.
    /// </summary>
    [Range(1, 300)]
    public int CommandTimeoutSeconds { get; set; } = 30;
}
