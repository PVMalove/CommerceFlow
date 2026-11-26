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

    /// <summary>Таймаут SQL-команд в секундах.</summary>
    [Range(1, 300)]
    public int CommandTimeoutSeconds { get; set; } = 30;

    /// <summary>Максимальный размер пула соединений Npgsql.</summary>
    [Range(5, 500)]
    public int MaxPoolSize { get; set; } = 100;

    /// <summary>Минимальный размер пула соединений Npgsql.</summary>
    [Range(0, 100)]
    public int MinPoolSize { get; set; } = 5;

    /// <summary>Строит итоговую строку подключения Npgsql с применёнными параметрами пула и таймаута.</summary>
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
}
