using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Inventory.Infrastructure;
using ProductsFlow.Inventory.Messaging.Kafka;
using ProductsFlow.Inventory.Persistence.Postgres;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Observability.Core;
using ProductsFlow.Observability.Core.Maintenance;
using ProductsFlow.Persistence.Postgres.Outbox;

namespace ProductsFlow.Inventory.Host.OutboxWorker;

/// <summary>
/// Параметры выделенного воркера ретрансляции PostgreSQL Outbox → Apache Kafka для Inventory.
/// </summary>
public sealed class InventoryOutboxWorkerOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "InventoryOutboxWorker";

    /// <summary>
    /// Включает фоновый цикл опроса <c>outbox_messages</c>.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Размер пакета за один запрос <c>FOR UPDATE SKIP LOCKED</c>.
    /// </summary>
    [Range(1, 500)]
    public int BatchSize { get; set; } = 50;

    /// <summary>
    /// Интервал паузы при пустой очереди outbox в миллисекундах.
    /// </summary>
    [Range(100, 60_000)]
    public int PollIntervalMilliseconds { get; set; } = 1000;

    /// <summary>
    /// Пауза перед повтором цикла после неожиданной ошибки подключения к БД/брокеру (секунды).
    /// </summary>
    [Range(1, 120)]
    public int ReconnectDelaySeconds { get; set; } = 5;
}

/// <summary>
/// Структурированные журналы <c>ProductsFlow.Inventory.Host.OutboxWorker</c> через <c>[LoggerMessage]</c>.
/// </summary>
internal static partial class InventoryOutboxWorkerLog
{
    [LoggerMessage(
        EventId = 6601,
        Level = LogLevel.Information,
        Message = "Inventory outbox batch completed: published={PublishedCount}, rescheduled={RescheduledCount}")]
    internal static partial void BatchCompleted(ILogger logger, int publishedCount, int rescheduledCount);

    [LoggerMessage(
        EventId = 6602,
        Level = LogLevel.Warning,
        Message = "Inventory outbox relay cycle failed; retrying in {DelaySeconds}s")]
    internal static partial void RelayCycleFailed(ILogger logger, Exception exception, int delaySeconds);
}

/// <summary>
/// Фоновый воркер доставки Transactional Outbox Inventory (<c>FOR UPDATE SKIP LOCKED</c>)
/// в Apache Kafka через <see cref="IOutboxTransport"/> с экспоненциальным backoff до 5 минут при сбоях брокера.
/// </summary>
/// <param name="outboxTransactions">Фабрика транзакций PostgreSQL для блокировки и обновления outbox.</param>
/// <param name="transport">Транспорт подтверждённой доставки в Apache Kafka (<c>acks=all</c>).</param>
/// <param name="optionsMonitor">Динамические параметры воркера.</param>
/// <param name="clock">Источник времени UTC.</param>
/// <param name="logger">Структурированный журнал воркера.</param>
public sealed class InventoryOutboxWorkerService(
    IOutboxTransactionFactory outboxTransactions,
    IOutboxTransport transport,
    IOptionsMonitor<InventoryOutboxWorkerOptions> optionsMonitor,
    TimeProvider clock,
    ILogger<InventoryOutboxWorkerService> logger) : BackgroundService
{
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var options = optionsMonitor.CurrentValue;
            if (!options.Enabled)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(options.PollIntervalMilliseconds), clock, stoppingToken);
                continue;
            }

            try
            {
                var processed = await ProcessBatchAsync(stoppingToken);
                if (processed == 0)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(options.PollIntervalMilliseconds), clock, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                InventoryOutboxWorkerLog.RelayCycleFailed(logger, exception, options.ReconnectDelaySeconds);
                await Task.Delay(TimeSpan.FromSeconds(options.ReconnectDelaySeconds), clock, stoppingToken);
            }
        }
    }

    internal async Task<int> ProcessBatchAsync(CancellationToken cancellationToken = default)
    {
        var options = optionsMonitor.CurrentValue;
        await using var transaction = await outboxTransactions.BeginAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var messages = await transaction.ClaimUnpublishedAsync(options.BatchSize, now, cancellationToken);
        if (messages.Count == 0)
        {
            return 0;
        }

        var publishedCount = 0;
        foreach (var message in messages)
        {
            var delivered = await transport.PublishAsync(message, cancellationToken);
            if (delivered)
            {
                publishedCount++;
                await transaction.SaveAsync(message with { PublishedAt = clock.GetUtcNow() }, cancellationToken);
            }
            else
            {
                var attempts = message.Attempts + 1;
                var delay = ComputeBackoff(attempts);
                await transaction.SaveAsync(
                    message with
                    {
                        Attempts = attempts,
                        NextAttemptAt = clock.GetUtcNow().Add(delay)
                    },
                    cancellationToken);
            }
        }

        await transaction.CommitAsync(cancellationToken);
        InventoryOutboxWorkerLog.BatchCompleted(logger, publishedCount, messages.Count - publishedCount);
        return publishedCount;
    }

    private static TimeSpan ComputeBackoff(int attempts)
    {
        var seconds = Math.Min(Math.Pow(2, Math.Clamp(attempts, 1, 10)), MaxBackoff.TotalSeconds);
        return TimeSpan.FromSeconds(seconds);
    }
}

/// <summary>
/// Модульная регистрация изолированного хоста <c>ProductsFlow.Inventory.Host.OutboxWorker</c>
/// (0 зависимостей от MassTransit, RabbitMQ, MongoDB и ASP.NET Core — Bulkhead Pattern).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует граф зависимостей воркера ретрансляции Outbox → Kafka.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddInventoryOutboxWorker(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<InventoryOutboxWorkerOptions>()
            .Bind(configuration.GetSection(InventoryOutboxWorkerOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddInventoryPostgresPersistence(configuration);
        services.AddInventoryKafkaMessaging(configuration);

        var connectionString = configuration["InventoryPostgres:ConnectionString"]
            ?? configuration.GetConnectionString("Inventory");
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            services.AddInventoryInfrastructure(connectionString);
        }

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IOutboxRetentionPruner, PostgresOutboxRetentionPruner>(provider =>
            new PostgresOutboxRetentionPruner(provider.GetRequiredService<NpgsqlDataSource>(), "inventory.outbox_messages")));
        services.AddOutboxRetentionCleanup(configuration);

        services.TryAddSingleton<InventoryOutboxWorkerService>();
        services.AddHostedService(provider => provider.GetRequiredService<InventoryOutboxWorkerService>());
        services.AddProductsFlowObservability(
            configuration,
            serviceName: "inventory-outbox-worker",
            activitySourceNames: [InventoryKafkaDiagnostics.SourceName],
            meterNames: [InventoryKafkaDiagnostics.SourceName]);

        return services;
    }
}
