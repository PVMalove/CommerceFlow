using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Order.Sagas.Persistence;

namespace ProductsFlow.Order.Host.Migrator;

/// <summary>
/// Идемпотентно применяет базовую SQL-схему Order (<c>001_initial.sql</c>), версионируемые SQL-миграции
/// (с журналом <c>public.order_schema_migrations</c> и <c>pg_advisory_xact_lock</c>) и EF Core миграции саги (<c>order_saga</c>).
/// </summary>
/// <param name="orderDataSource">Пул подключений основной БД Order.</param>
/// <param name="sagaContextFactory">Фабрика контекста <see cref="OrderSagaDbContext"/> для схемы саги.</param>
/// <param name="optionsMonitor">Параметры путей и таймаутов миграции.</param>
/// <param name="logger">Журнал выполнения миграций.</param>
public sealed class OrderMigrationRunner(
    NpgsqlDataSource orderDataSource,
    IDbContextFactory<OrderSagaDbContext> sagaContextFactory,
    IOptionsMonitor<OrderMigratorOptions> optionsMonitor,
    ILogger<OrderMigrationRunner> logger)
{
    private const string AdvisoryLockKey = "productsflow.order.migrations";

    /// <summary>
    /// Выполняет идемпотентную миграцию основной схемы Order, инкрементальных SQL-скриптов и EF Core миграций <see cref="OrderSagaDbContext"/>.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции миграции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после применения всех схем.</returns>
    public async Task MigrateAsync(CancellationToken cancellationToken = default)
    {
        var options = optionsMonitor.CurrentValue;
        await ApplyOrderSqlMigrationsAsync(options, cancellationToken);

        await using var sagaContext = await sagaContextFactory.CreateDbContextAsync(cancellationToken);
        await sagaContext.Database.MigrateAsync(cancellationToken);
        OrderMigratorLog.SagaMigrationsApplied(logger);
    }

    private async Task ApplyOrderSqlMigrationsAsync(
        OrderMigratorOptions options,
        CancellationToken cancellationToken)
    {
        var initialScriptPath = Path.IsPathRooted(options.InitialScriptPath)
            ? options.InitialScriptPath
            : Path.Combine(AppContext.BaseDirectory, options.InitialScriptPath);

        if (!File.Exists(initialScriptPath))
        {
            throw new FileNotFoundException(
                $"Order initial migration script was not found at '{initialScriptPath}'.",
                initialScriptPath);
        }

        var migrationsDirectory = Path.GetDirectoryName(initialScriptPath) ?? AppContext.BaseDirectory;
        var initialScriptName = Path.GetFileName(initialScriptPath);

        await using var connection = await orderDataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await ExecuteNonQueryAsync(
            connection,
            transaction,
            $"SELECT pg_advisory_xact_lock(hashtext('{AdvisoryLockKey}'));",
            options.CommandTimeoutSeconds,
            cancellationToken);

        await ExecuteNonQueryAsync(
            connection,
            transaction,
            """
            CREATE TABLE IF NOT EXISTS public.order_schema_migrations (
                version text PRIMARY KEY,
                applied_at timestamptz NOT NULL DEFAULT now()
            );
            """,
            options.CommandTimeoutSeconds,
            cancellationToken);

        bool baseSchemaMissing;
        await using (var checkCommand = connection.CreateCommand())
        {
            checkCommand.Transaction = transaction;
            checkCommand.CommandText = "SELECT to_regclass('public.carts') IS NULL;";
            checkCommand.CommandTimeout = options.CommandTimeoutSeconds;
            var result = await checkCommand.ExecuteScalarAsync(cancellationToken);
            baseSchemaMissing = result is true;
        }

        if (baseSchemaMissing)
        {
            var initialSql = await File.ReadAllTextAsync(initialScriptPath, cancellationToken);
            await ExecuteNonQueryAsync(connection, transaction, initialSql, options.CommandTimeoutSeconds, cancellationToken);
            await RecordMigrationVersionAsync(connection, transaction, initialScriptName, options.CommandTimeoutSeconds, cancellationToken);
            OrderMigratorLog.BaseSchemaInitialized(logger, initialScriptName);
        }
        else
        {
            await RecordMigrationVersionAsync(connection, transaction, initialScriptName, options.CommandTimeoutSeconds, cancellationToken);
            OrderMigratorLog.BaseSchemaAlreadyInitialized(logger);
        }

        var appliedVersions = await LoadAppliedVersionsAsync(
            connection,
            transaction,
            options.CommandTimeoutSeconds,
            cancellationToken);

        var incrementalScripts = Directory
            .EnumerateFiles(migrationsDirectory, "*.sql", SearchOption.TopDirectoryOnly)
            .Where(path => !string.Equals(Path.GetFileName(path), initialScriptName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)
            .ToArray();

        foreach (var scriptPath in incrementalScripts)
        {
            var version = Path.GetFileName(scriptPath);
            if (appliedVersions.Contains(version))
            {
                continue;
            }

            var sql = await File.ReadAllTextAsync(scriptPath, cancellationToken);
            await ExecuteNonQueryAsync(connection, transaction, sql, options.CommandTimeoutSeconds, cancellationToken);
            await RecordMigrationVersionAsync(connection, transaction, version, options.CommandTimeoutSeconds, cancellationToken);
            OrderMigratorLog.IncrementalMigrationApplied(logger, version);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task ExecuteNonQueryAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.CommandTimeout = timeoutSeconds;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task RecordMigrationVersionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string version,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "INSERT INTO public.order_schema_migrations (version) VALUES (@version) ON CONFLICT (version) DO NOTHING;";
        command.Parameters.AddWithValue("version", version);
        command.CommandTimeout = timeoutSeconds;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<HashSet<string>> LoadAppliedVersionsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        var applied = new HashSet<string>(StringComparer.Ordinal);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT version FROM public.order_schema_migrations;";
        command.CommandTimeout = timeoutSeconds;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            applied.Add(reader.GetString(0));
        }

        return applied;
    }
}
