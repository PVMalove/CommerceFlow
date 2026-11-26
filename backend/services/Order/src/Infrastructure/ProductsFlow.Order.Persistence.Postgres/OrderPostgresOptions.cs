using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Order.Persistence.Postgres;

/// <summary>
/// Параметры подключения и тюнинга пула PostgreSQL микросервиса Order.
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
    public string ConnectionString
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Таймаут выполнения команд PostgreSQL в секундах.
    /// </summary>
    [Range(1, 300)]
    public int CommandTimeoutSeconds
    {
        get;
        set;
    } = 30;

    /// <summary>
    /// Максимальный размер пула соединений Npgsql (применяется, если не задан явно в строке подключения).
    /// </summary>
    [Range(1, 500)]
    public int MaxPoolSize
    {
        get;
        set;
    } = 50;

    /// <summary>
    /// Минимальный размер пула соединений Npgsql.
    /// </summary>
    [Range(0, 100)]
    public int MinPoolSize
    {
        get;
        set;
    } = 2;

    /// <summary>
    /// Время жизни простаивающего соединения в пуле Npgsql (в секундах).
    /// </summary>
    [Range(10, 3600)]
    public int ConnectionIdleLifetimeSeconds
    {
        get;
        set;
    } = 300;
}
