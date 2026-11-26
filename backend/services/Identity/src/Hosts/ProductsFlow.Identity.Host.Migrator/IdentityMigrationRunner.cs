using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Identity.Persistence.Postgres;

namespace ProductsFlow.Identity.Host.Migrator;

internal static partial class IdentityMigratorLog
{
    [LoggerMessage(EventId = 7501, Level = LogLevel.Information, Message = "Applying Identity SQL migration {ScriptName} (concurrent={IsConcurrent})")]
    internal static partial void ApplyingMigration(ILogger logger, string scriptName, bool isConcurrent);

    [LoggerMessage(EventId = 7502, Level = LogLevel.Information, Message = "Skipping already applied Identity SQL migration {ScriptName}")]
    internal static partial void SkippingMigration(ILogger logger, string scriptName);

    [LoggerMessage(EventId = 7503, Level = LogLevel.Information, Message = "Identity PostgreSQL migrations completed ({AppliedCount} applied, {SkippedCount} skipped)")]
    internal static partial void MigrationsCompleted(ILogger logger, int appliedCount, int skippedCount);
}

/// <summary>
/// Идемпотентный исполнитель SQL-миграций PostgreSQL Identity (001–012):
/// ведёт таблицу <c>identity_schema_migrations</c> и безопасно выполняет как транзакционные скрипты,
/// так и autocommit-скрипты <c>CREATE [UNIQUE] INDEX CONCURRENTLY</c> вне явной транзакции.
/// </summary>
/// <param name="postgresOptions">Параметры подключения PostgreSQL Identity.</param>
/// <param name="migratorOptions">Параметры каталога SQL-миграций.</param>
/// <param name="logger">Структурированный журнал мигратора.</param>
public sealed class IdentityMigrationRunner(
    IOptionsMonitor<IdentityPostgresOptions> postgresOptions,
    IOptionsMonitor<IdentityMigratorOptions> migratorOptions,
    ILogger<IdentityMigrationRunner> logger)
{
    private const string EnsureHistoryTableSql = """
                                                 CREATE TABLE IF NOT EXISTS identity_schema_migrations (
                                                     script_name text PRIMARY KEY,
                                                     applied_at timestamptz NOT NULL DEFAULT now()
                                                 );
                                                 """;

    /// <summary>Выполняет выбранные шаги миграции согласно <paramref name="command"/>.</summary>
    /// <param name="command">Команда CLI с выбранными этапами.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    public async Task ExecuteAsync(IdentityMigratorCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.RunPostgresMigrations)
        {
            await MigratePostgresAsync(cancellationToken);
        }
    }

    /// <summary>Проверяет, содержит ли SQL-скрипт оператор <c>CONCURRENTLY</c>, требующий autocommit-выполнения.</summary>
    /// <param name="sql">Содержимое SQL-скрипта.</param>
    /// <returns><c>true</c>, если скрипт использует <c>CONCURRENTLY</c>.</returns>
    public static bool RequiresAutocommit(string sql) =>
        sql.Contains("CONCURRENTLY", StringComparison.OrdinalIgnoreCase);

    /// <summary>Применяет все неприменённые SQL-миграции Identity по возрастанию имени файла.</summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    public async Task MigratePostgresAsync(CancellationToken cancellationToken = default)
    {
        var directory = migratorOptions.CurrentValue.MigrationsDirectory;
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"Identity SQL migrations directory not found at '{directory}'.");
        }

        var files = Directory.GetFiles(directory, "*.sql").Order(StringComparer.Ordinal).ToArray();
        await using var connection = new NpgsqlConnection(postgresOptions.CurrentValue.BuildEffectiveConnectionString());
        await connection.OpenAsync(cancellationToken);

        await using (var ensure = new NpgsqlCommand(EnsureHistoryTableSql, connection))
        {
            await ensure.ExecuteNonQueryAsync(cancellationToken);
        }

        var applied = new HashSet<string>(StringComparer.Ordinal);
        await using (var select = new NpgsqlCommand("SELECT script_name FROM identity_schema_migrations", connection))
        await using (var reader = await select.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                applied.Add(reader.GetString(0));
            }
        }

        var appliedCount = 0;
        var skippedCount = 0;
        foreach (var file in files)
        {
            var scriptName = Path.GetFileName(file);
            if (applied.Contains(scriptName))
            {
                IdentityMigratorLog.SkippingMigration(logger, scriptName);
                skippedCount++;
                continue;
            }

            var sql = await File.ReadAllTextAsync(file, cancellationToken);
            var isConcurrent = RequiresAutocommit(sql);
            IdentityMigratorLog.ApplyingMigration(logger, scriptName, isConcurrent);

            await using (var command = new NpgsqlCommand(sql, connection))
            {
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var record = new NpgsqlCommand(
                             "INSERT INTO identity_schema_migrations (script_name) VALUES (@script_name) ON CONFLICT DO NOTHING",
                             connection))
            {
                record.Parameters.AddWithValue("script_name", scriptName);
                await record.ExecuteNonQueryAsync(cancellationToken);
            }

            appliedCount++;
        }

        IdentityMigratorLog.MigrationsCompleted(logger, appliedCount, skippedCount);
    }
}
