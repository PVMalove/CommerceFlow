using System.ComponentModel.DataAnnotations;
using Npgsql;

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
    /// Опциональная строка подключения к read-replica PostgreSQL Order для read-only запросов
    /// (<c>GET /api/v1/orders/{orderId}</c>). При отсутствии используется primary <see cref="ConnectionString"/>.
    /// </summary>
    public string? ReadOnlyConnectionString
    {
        get;
        set;
    }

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

    /// <summary>
    /// Признак того, что настроена отдельная строка подключения к read-replica.
    /// </summary>
    public bool HasDedicatedReadReplica =>
        !string.IsNullOrWhiteSpace(ReadOnlyConnectionString)
        && !string.Equals(ReadOnlyConnectionString.Trim(), ConnectionString.Trim(), StringComparison.Ordinal);

    /// <summary>
    /// Строит эффективную строку подключения к primary PostgreSQL Order без перезаписи явных параметров пула.
    /// </summary>
    /// <returns>Нормализованная строка подключения Npgsql.</returns>
    public string BuildEffectiveConnectionString() => ApplyPoolDefaults(ConnectionString);

    /// <summary>
    /// Строит эффективную строку подключения к read-replica PostgreSQL Order (или fallback на primary).
    /// </summary>
    /// <returns>Нормализованная строка подключения для read-only запросов.</returns>
    public string BuildEffectiveReadOnlyConnectionString() =>
        ApplyPoolDefaults(HasDedicatedReadReplica ? ReadOnlyConnectionString! : ConnectionString);

    private string ApplyPoolDefaults(string rawConnectionString)
    {
        var connectionStringBuilder = new NpgsqlConnectionStringBuilder(rawConnectionString);
        if (!connectionStringBuilder.ShouldSerialize("Command Timeout"))
        {
            connectionStringBuilder.CommandTimeout = CommandTimeoutSeconds;
        }

        if (!connectionStringBuilder.ShouldSerialize("Maximum Pool Size"))
        {
            connectionStringBuilder.MaxPoolSize = MaxPoolSize;
        }

        if (!connectionStringBuilder.ShouldSerialize("Minimum Pool Size"))
        {
            connectionStringBuilder.MinPoolSize =
                Math.Min(MinPoolSize, connectionStringBuilder.MaxPoolSize);
        }

        if (!connectionStringBuilder.ShouldSerialize("Connection Idle Lifetime"))
        {
            connectionStringBuilder.ConnectionIdleLifetime = ConnectionIdleLifetimeSeconds;
        }

        return connectionStringBuilder.ConnectionString;
    }
}
