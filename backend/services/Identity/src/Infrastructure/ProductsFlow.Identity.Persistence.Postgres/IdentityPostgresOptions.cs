using System.ComponentModel.DataAnnotations;
using Npgsql;

namespace ProductsFlow.Identity.Persistence.Postgres;

/// <summary>
/// Параметры подключения и пула PostgreSQL для микросервиса Identity.
/// </summary>
public sealed class IdentityPostgresOptions
{
    /// <summary>Имя секции конфигурации по умолчанию.</summary>
    public const string SectionName = "IdentityPostgres";

    /// <summary>Строка подключения PostgreSQL Identity (никогда не логируется).</summary>
    [Required]
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>
    /// Опциональная строка подключения к read-replica PostgreSQL Identity для read-only запросов
    /// (например, <c>/api/v1/users/me</c>). Если не задана, используется primary <see cref="ConnectionString"/>.
    /// </summary>
    public string? ReadOnlyConnectionString { get; set; }

    /// <summary>Таймаут SQL-команд в секундах.</summary>
    [Range(1, 300)]
    public int CommandTimeoutSeconds { get; set; } = 30;

    /// <summary>Максимальный размер пула соединений Npgsql.</summary>
    [Range(5, 500)]
    public int MaxPoolSize { get; set; } = 100;

    /// <summary>Минимальный размер пула соединений Npgsql.</summary>
    [Range(0, 100)]
    public int MinPoolSize { get; set; } = 5;

    /// <summary>
    /// Признак того, что настроена отдельная строка подключения к read-replica.
    /// </summary>
    public bool HasDedicatedReadReplica =>
        !string.IsNullOrWhiteSpace(ReadOnlyConnectionString)
        && !string.Equals(ReadOnlyConnectionString.Trim(), ConnectionString.Trim(), StringComparison.Ordinal);

    /// <summary>Строит итоговую строку подключения Npgsql с применёнными параметрами пула и таймаута.</summary>
    /// <returns>Подготовленная строка подключения Npgsql.</returns>
    public string BuildEffectiveConnectionString() => ApplyPoolDefaults(ConnectionString);

    /// <summary>
    /// Строит итоговую строку подключения к read-replica Npgsql (или к primary, если read-replica не задана).
    /// </summary>
    /// <returns>Подготовленная строка подключения для read-only запросов.</returns>
    public string BuildEffectiveReadOnlyConnectionString() =>
        ApplyPoolDefaults(HasDedicatedReadReplica ? ReadOnlyConnectionString! : ConnectionString);

    private string ApplyPoolDefaults(string rawConnectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(rawConnectionString);
        if (!builder.ShouldSerialize("Command Timeout"))
        {
            builder.CommandTimeout = CommandTimeoutSeconds;
        }

        if (!builder.ShouldSerialize("Maximum Pool Size"))
        {
            builder.MaxPoolSize = MaxPoolSize;
        }

        if (!builder.ShouldSerialize("Minimum Pool Size"))
        {
            builder.MinPoolSize = Math.Min(MinPoolSize, builder.MaxPoolSize);
        }

        return builder.ConnectionString;
    }
}
