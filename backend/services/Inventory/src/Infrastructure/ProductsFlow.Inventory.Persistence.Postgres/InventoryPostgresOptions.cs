using System.ComponentModel.DataAnnotations;
using Npgsql;

namespace ProductsFlow.Inventory.Persistence.Postgres;

/// <summary>
/// Параметры подключения и пула PostgreSQL Write DB для микросервиса Inventory.
/// </summary>
public sealed class InventoryPostgresOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "InventoryPostgres";

    /// <summary>
    /// Строка подключения PostgreSQL Write DB (primary, никогда не логируется).
    /// </summary>
    [Required]
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>
    /// Опциональная строка подключения к HA read-replica (только для аудита и отчётов; все мутации и резервы идут строго на primary).
    /// </summary>
    public string? ReadOnlyConnectionString { get; set; }

    /// <summary>
    /// Таймаут SQL-команд в секундах.
    /// </summary>
    [Range(1, 300)]
    public int CommandTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Максимальный размер пула соединений Npgsql.
    /// </summary>
    [Range(5, 500)]
    public int MaxPoolSize { get; set; } = 100;

    /// <summary>
    /// Минимальный размер пула соединений Npgsql.
    /// </summary>
    [Range(0, 100)]
    public int MinPoolSize { get; set; } = 5;

    /// <summary>
    /// Строит итоговую строку подключения Npgsql с применёнными параметрами пула и таймаута.
    /// </summary>
    /// <returns>Подготовленная строка подключения Npgsql.</returns>
    public string BuildEffectiveConnectionString()
    {
        var builder = new NpgsqlConnectionStringBuilder(ConnectionString)
        {
            CommandTimeout = CommandTimeoutSeconds,
            MaxPoolSize = MaxPoolSize,
            MinPoolSize = Math.Min(MinPoolSize, MaxPoolSize)
        };

        return builder.ConnectionString;
    }

    /// <summary>
    /// Строит строку подключения к read-replica (или возвращает <c>null</c>, если реплика не сконфигурирована).
    /// </summary>
    /// <returns>Строка подключения Npgsql к standby либо <c>null</c>.</returns>
    public string? BuildEffectiveReadOnlyConnectionString()
    {
        if (string.IsNullOrWhiteSpace(ReadOnlyConnectionString))
        {
            return null;
        }

        var builder = new NpgsqlConnectionStringBuilder(ReadOnlyConnectionString)
        {
            CommandTimeout = CommandTimeoutSeconds,
            MaxPoolSize = MaxPoolSize,
            MinPoolSize = Math.Min(MinPoolSize, MaxPoolSize)
        };

        return builder.ConnectionString;
    }
}
