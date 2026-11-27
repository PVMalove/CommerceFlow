using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ProductsFlow.Observability.Core;
using ProductsFlow.Support.Infrastructure;
using ProductsFlow.Support.Persistence.Postgres;
using ProductsFlow.Support.Storage.Audio;

namespace ProductsFlow.Support.Host.Migrator;

/// <summary>
/// Разобранная CLI-команда K8s PreSync Job <c>ProductsFlow.Support.Host.Migrator</c>.
/// </summary>
/// <param name="RunPostgresMigrations">Применить EF Core миграции схемы <c>support</c> (<c>--migrate</c>).</param>
/// <param name="PrepareAudioBucket">Инициализировать приватный MinIO/S3 бакет аудиозаписей (<c>--prepare-audio</c>).</param>
/// <param name="ImportPythonHistory">Импортировать историю обращений из legacy Python БД (<c>--import-python-history</c>).</param>
public sealed record SupportMigratorCommand(
    bool RunPostgresMigrations,
    bool PrepareAudioBucket,
    bool ImportPythonHistory)
{
    /// <summary>
    /// Разбирает аргументы командной строки, отклоняя неизвестные флаги и пустой запуск.
    /// </summary>
    /// <param name="args">Аргументы процесса.</param>
    /// <returns>Разобранная команда мигратора.</returns>
    /// <exception cref="ArgumentException">Передан неизвестный аргумент или не указана ни одна операция.</exception>
    public static SupportMigratorCommand Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var migrate = false;
        var prepareAudio = false;
        var importHistory = false;

        foreach (var arg in args)
        {
            switch (arg)
            {
                case "--migrate":
                    migrate = true;
                    break;
                case "--prepare-audio":
                    prepareAudio = true;
                    break;
                case "--import-python-history":
                    importHistory = true;
                    break;
                default:
                    throw new ArgumentException(
                        $"Unknown Support migrator argument '{arg}'. Supported: --migrate, --prepare-audio, --import-python-history.");
            }
        }

        if (!migrate && !prepareAudio && !importHistory)
        {
            throw new ArgumentException(
                "Specify at least one flag: --migrate, --prepare-audio and/or --import-python-history.");
        }

        return new SupportMigratorCommand(migrate, prepareAudio, importHistory);
    }
}

/// <summary>
/// Структурированные журналы мигратора Support через <c>[LoggerMessage]</c>.
/// </summary>
internal static partial class SupportMigratorLog
{
    [LoggerMessage(EventId = 7501, Level = LogLevel.Information, Message = "Support PostgreSQL migrations (schema support) completed")]
    internal static partial void PostgresMigrationsCompleted(ILogger logger);

    [LoggerMessage(EventId = 7502, Level = LogLevel.Information, Message = "Support MinIO/S3 audio bucket prepared")]
    internal static partial void AudioBucketPrepared(ILogger logger);

    [LoggerMessage(EventId = 7503, Level = LogLevel.Information, Message = "Imported legacy Python Support tickets: {TicketCount}")]
    internal static partial void LegacyHistoryImported(ILogger logger, int ticketCount);
}

/// <summary>
/// Параметры PreSync Job миграции Support.
/// </summary>
public sealed class SupportMigratorOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "SupportMigrator";

    /// <summary>
    /// Необязательная строка подключения legacy Python БД (нужна только для <c>--import-python-history</c>).
    /// </summary>
    public string? LegacySupportConnectionString { get; set; }

    /// <summary>
    /// Таймаут одной операции миграции в секундах.
    /// </summary>
    [Range(5, 600)]
    public int CommandTimeoutSeconds { get; set; } = 120;
}

/// <summary>
/// Исполнитель CLI-операций <c>--migrate</c>, <c>--prepare-audio</c> и <c>--import-python-history</c>.
/// </summary>
/// <param name="serviceProvider">Корневой scoped провайдер сервисов.</param>
/// <param name="configuration">Корневая конфигурация хоста.</param>
/// <param name="logger">Структурированный журнал мигратора.</param>
public sealed class SupportMigrationRunner(
    IServiceProvider serviceProvider,
    IConfiguration configuration,
    ILogger<SupportMigrationRunner> logger)
{
    /// <summary>
    /// Выполняет выбранные шаги миграции согласно <paramref name="command"/>.
    /// </summary>
    /// <param name="command">Команда CLI с выбранными этапами.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    public async Task ExecuteAsync(SupportMigratorCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.RunPostgresMigrations)
        {
            await serviceProvider.MigrateSupportAsync(cancellationToken);
            SupportMigratorLog.PostgresMigrationsCompleted(logger);
        }

        if (command.PrepareAudioBucket)
        {
            await serviceProvider.PrepareSupportAudioAsync(cancellationToken);
            SupportMigratorLog.AudioBucketPrepared(logger);
        }

        if (command.ImportPythonHistory)
        {
            await serviceProvider.VerifySupportSchemaAsync(cancellationToken);
            var source = configuration["SupportMigrator:LegacySupportConnectionString"]
                ?? configuration.GetConnectionString("LegacySupport")
                ?? throw new InvalidOperationException("Configure SupportMigrator:LegacySupportConnectionString or ConnectionStrings:LegacySupport.");

            var imported = await serviceProvider.ImportSupportHistoryAsync(source, cancellationToken);
            SupportMigratorLog.LegacyHistoryImported(logger, imported);
        }
    }
}

/// <summary>
/// Модульная регистрация хоста миграций <c>ProductsFlow.Support.Host.Migrator</c> (Workstation GC, без ASP.NET Core).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует зависимости PreSync Job миграции Support.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddSupportMigrator(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<SupportMigratorOptions>()
            .Bind(configuration.GetSection(SupportMigratorOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSupportPostgresPersistence(configuration);
        services.AddSupportAudioStorage(configuration);

        var connectionString = configuration["SupportPostgres:ConnectionString"]
            ?? configuration.GetConnectionString("Support")
            ?? "Host=localhost;Database=productsflow_support;Username=postgres";
        services.AddSupportStorage(connectionString);
        services.AddScoped<SupportMigrationRunner>();

        services.AddProductsFlowObservability(
            configuration,
            serviceName: "support-migrator");

        return services;
    }
}
