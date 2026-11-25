using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Order.Sagas.Persistence;

namespace ProductsFlow.Order.Host.Migrator;

/// <summary>
/// Идемпотентно применяет базовую SQL-схему Order (<c>001_initial.sql</c>) и EF Core миграции саги (<c>order_saga</c>).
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
    /// <summary>
    /// Выполняет идемпотентную миграцию основной схемы Order и EF Core миграции <see cref="OrderSagaDbContext"/>.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции миграции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после применения обеих схем.</returns>
    public async Task MigrateAsync(CancellationToken cancellationToken = default)
    {
        var options = optionsMonitor.CurrentValue;
        await ApplyInitialOrderSchemaIfMissingAsync(options, cancellationToken);

        await using var sagaContext = await sagaContextFactory.CreateDbContextAsync(cancellationToken);
        await sagaContext.Database.MigrateAsync(cancellationToken);
        logger.LogInformation("EF Core миграции схемы order_saga успешно применены");
    }

    private async Task ApplyInitialOrderSchemaIfMissingAsync(
        OrderMigratorOptions options,
        CancellationToken cancellationToken)
    {
        await using var connection = await orderDataSource.OpenConnectionAsync(cancellationToken);

        bool schemaMissing;
        await using (var checkCommand = connection.CreateCommand())
        {
            checkCommand.CommandText = "SELECT to_regclass('public.carts') IS NULL;";
            checkCommand.CommandTimeout = options.CommandTimeoutSeconds;
            var result = await checkCommand.ExecuteScalarAsync(cancellationToken);
            schemaMissing = result is true;
        }

        if (!schemaMissing)
        {
            logger.LogInformation("Базовая схема PostgreSQL Order (public.carts) уже инициализирована; повторный пропуск");
            return;
        }

        var scriptPath = Path.IsPathRooted(options.InitialScriptPath)
            ? options.InitialScriptPath
            : Path.Combine(AppContext.BaseDirectory, options.InitialScriptPath);

        if (!File.Exists(scriptPath))
        {
            throw new FileNotFoundException(
                $"Order initial migration script was not found at '{scriptPath}'.",
                scriptPath);
        }

        var sql = await File.ReadAllTextAsync(scriptPath, cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var applyCommand = connection.CreateCommand();
        applyCommand.Transaction = transaction;
        applyCommand.CommandText = sql;
        applyCommand.CommandTimeout = options.CommandTimeoutSeconds;
        await applyCommand.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation("Базовая схема PostgreSQL Order успешно инициализирована из скрипта");
    }
}
