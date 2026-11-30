using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Inventory.Persistence.Postgres;
using ProductsFlow.Inventory.ReadModel.MongoDb;
using ProductsFlow.Inventory.Sagas;
using ProductsFlow.Inventory.Worker.Persistence;
using ProductsFlow.Observability.Core;

namespace ProductsFlow.Inventory.Host.Migrator;

/// <summary>
/// Разобранная команда CLI для K8s PreSync Job <c>ProductsFlow.Inventory.Host.Migrator</c>.
/// </summary>
/// <param name="RunPostgresMigrations">Применить SQL-схему PostgreSQL и EF Core <c>inventory_inbox</c> (<c>--migrate</c>).</param>
/// <param name="BootstrapMongoReadModel">Создать индексы коллекций MongoDB Read-Model (<c>--bootstrap-readmodel</c>).</param>
public sealed record InventoryMigratorCommand(bool RunPostgresMigrations, bool BootstrapMongoReadModel)
{
    /// <summary>
    /// Разбирает аргументы командной строки, отклоняя неизвестные флаги и пустой запуск.
    /// </summary>
    /// <param name="args">Аргументы процесса.</param>
    /// <returns>Разобранная команда выполнения.</returns>
    /// <exception cref="ArgumentException">Передан неизвестный аргумент либо не указана ни одна операция.</exception>
    public static InventoryMigratorCommand Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var migrate = false;
        var bootstrapReadModel = false;

        foreach (var arg in args)
        {
            switch (arg)
            {
                case "--migrate":
                    migrate = true;
                    break;
                case "--bootstrap-readmodel":
                    bootstrapReadModel = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown Inventory migrator argument '{arg}'. Supported: --migrate, --bootstrap-readmodel.");
            }
        }

        if (!migrate && !bootstrapReadModel)
        {
            throw new ArgumentException("Specify at least one flag: --migrate and/or --bootstrap-readmodel.");
        }

        return new InventoryMigratorCommand(migrate, bootstrapReadModel);
    }
}

/// <summary>
/// Структурированные журналы хоста миграций Inventory через <c>[LoggerMessage]</c>.
/// </summary>
internal static partial class InventoryMigratorLog
{
    [LoggerMessage(EventId = 6501, Level = LogLevel.Information, Message = "Applying Inventory PostgreSQL schema from {ScriptPath}")]
    internal static partial void ApplyingPostgresSchema(ILogger logger, string scriptPath);

    [LoggerMessage(EventId = 6502, Level = LogLevel.Information, Message = "Inventory PostgreSQL and inventory_inbox migrations completed")]
    internal static partial void PostgresMigrationsCompleted(ILogger logger);

    [LoggerMessage(EventId = 6503, Level = LogLevel.Information, Message = "Inventory MongoDB Read-Model indexes bootstrapped")]
    internal static partial void MongoReadModelBootstrapped(ILogger logger);
}

/// <summary>
/// Параметры одноразового K8s PreSync Job миграции баз данных микросервиса Inventory.
/// </summary>
public sealed class InventoryMigratorOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "InventoryMigrator";

    /// <summary>
    /// Путь к базовому SQL-скрипту основной схемы PostgreSQL Inventory.
    /// </summary>
    [Required]
    public string InitialScriptPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "Migrations", "001_initial.sql");

    /// <summary>
    /// Путь к миграции хеш-партиционирования остатков.
    /// </summary>
    [Required]
    public string PartitionScriptPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "Migrations", "002_partition_inventory.sql");

    /// <summary>
    /// Путь к миграции монотонных версий, индексов retention и autovacuum PostgreSQL 18.
    /// </summary>
    [Required]
    public string HighloadTuningScriptPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "Migrations", "003_highload_versions_and_autovacuum.sql");

    /// <summary>
    /// Путь к миграции аренды (<c>lease_id</c>) для пакетного Leased Outbox PostgreSQL.
    /// </summary>
    [Required]
    public string OutboxLeaseScriptPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "Migrations", "004_outbox_lease.sql");
}

/// <summary>
/// Полиглотный исполнитель миграций PostgreSQL (основная схема + <c>inventory_inbox</c>) и индексов MongoDB Read-Model.
/// </summary>
/// <param name="postgresOptions">Параметры подключения PostgreSQL Write DB.</param>
/// <param name="migratorOptions">Параметры пути SQL-скрипта.</param>
/// <param name="inboxDbContext">Контекст схемы <c>inventory_inbox</c>.</param>
/// <param name="mongoSchemaInitializer">Инициализатор индексов MongoDB Read-Model.</param>
/// <param name="logger">Структурированный журнал мигратора.</param>
public sealed class InventoryMigrationRunner(
    IOptions<InventoryPostgresOptions> postgresOptions,
    IOptions<InventoryMigratorOptions> migratorOptions,
    InventoryInboxDbContext inboxDbContext,
    IInventoryReadModelSchemaInitializer mongoSchemaInitializer,
    ILogger<InventoryMigrationRunner> logger)
{
    /// <summary>
    /// Выполняет выбранные шаги миграции согласно <paramref name="command"/>.
    /// </summary>
    /// <param name="command">Команда CLI с выбранными этапами.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    public async Task ExecuteAsync(InventoryMigratorCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.RunPostgresMigrations)
        {
            await MigratePostgresAsync(cancellationToken);
        }

        if (command.BootstrapMongoReadModel)
        {
            await mongoSchemaInitializer.EnsureIndexesAsync(cancellationToken);
            InventoryMigratorLog.MongoReadModelBootstrapped(logger);
        }
    }

    /// <summary>
    /// Применяет SQL-схему Inventory и EF Core миграции схемы <c>inventory_inbox</c>.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    public async Task MigratePostgresAsync(CancellationToken cancellationToken = default)
    {
        var options = migratorOptions.Value;
        await using var connection = new NpgsqlConnection(postgresOptions.Value.BuildEffectiveConnectionString());
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var migrationLock = new NpgsqlCommand("SELECT pg_advisory_xact_lock(692103, 2)", connection, transaction))
        {
            await migrationLock.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var scriptPath in new[] { options.InitialScriptPath, options.PartitionScriptPath, options.HighloadTuningScriptPath, options.OutboxLeaseScriptPath })
        {
            InventoryMigratorLog.ApplyingPostgresSchema(logger, scriptPath);
            var sql = await File.ReadAllTextAsync(scriptPath, cancellationToken);
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        await inboxDbContext.Database.MigrateAsync(cancellationToken);
        InventoryMigratorLog.PostgresMigrationsCompleted(logger);
    }
}

/// <summary>
/// Модульная регистрация хоста миграций <c>ProductsFlow.Inventory.Host.Migrator</c> (Workstation GC, без ASP.NET Core).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует зависимости PreSync Job миграции Inventory.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddInventoryMigrator(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<InventoryMigratorOptions>()
            .Bind(configuration.GetSection(InventoryMigratorOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddInventoryPostgresPersistence(configuration);
        services.AddInventoryMongoReadModel(configuration);

        var connectionString = configuration["InventoryPostgres:ConnectionString"]
            ?? configuration.GetConnectionString("Inventory")
            ?? "Host=localhost;Database=productsflow_inventory;Username=postgres";
        services.AddInventorySagaInbox(connectionString);
        services.AddScoped<InventoryMigrationRunner>();

        services.AddProductsFlowObservability(
            configuration,
            serviceName: "inventory-migrator");

        return services;
    }
}
