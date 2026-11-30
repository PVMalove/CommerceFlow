using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Diagnostics.Metrics;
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
/// Метрики доменного PostgreSQL → Kafka Outbox для Inventory (<c>ProductsFlow.Inventory.Outbox</c>):
/// размер пакета, счётчики доставки/повторов, задержка commit→Kafka confirm и время удержания транзакции БД.
/// </summary>
public sealed class InventoryOutboxMetrics : IDisposable
{
    /// <summary>
    /// Каноническое имя <see cref="Meter"/> для подключения в OpenTelemetry / Prometheus.
    /// </summary>
    public const string MeterName = "ProductsFlow.Inventory.Outbox";

    private readonly Meter meter;
    private readonly Counter<long> messagesCounter;
    private readonly Histogram<int> batchSizeHistogram;
    private readonly Histogram<double> publishLagMs;
    private readonly Histogram<double> txDurationMs;

    /// <summary>
    /// Инициализирует инструменты OpenTelemetry для мониторинга Outbox-воркера.
    /// </summary>
    public InventoryOutboxMetrics()
    {
        meter = new Meter(MeterName, "1.0.0");
        messagesCounter = meter.CreateCounter<long>(
            name: "inventory.outbox.messages",
            unit: "{message}",
            description: "Количество обработанных сообщений доменного Outbox Inventory по исходам.");
        batchSizeHistogram = meter.CreateHistogram<int>(
            name: "inventory.outbox.batch_size",
            unit: "{message}",
            description: "Размер захваченного пакета FOR UPDATE SKIP LOCKED.");
        publishLagMs = meter.CreateHistogram<double>(
            name: "inventory.outbox.publish_lag_ms",
            unit: "ms",
            description: "Задержка от фиксации события в PostgreSQL до подтверждения Kafka (acks=all).");
        txDurationMs = meter.CreateHistogram<double>(
            name: "inventory.outbox.tx_duration_ms",
            unit: "ms",
            description: "Длительность удержания транзакции захвата и фиксации пакета Outbox.");
    }

    /// <summary>
    /// Фиксирует размер захваченного пакета Outbox.
    /// </summary>
    /// <param name="batchSize">Количество захваченных записей.</param>
    public void RecordBatchSize(int batchSize) => batchSizeHistogram.Record(batchSize);

    /// <summary>
    /// Фиксирует исход обработки одного сообщения Outbox.
    /// </summary>
    /// <param name="eventType">Тип события (например, <c>inventory.stock_adjusted.v1</c>).</param>
    /// <param name="outcome">Исход (<c>published</c>, <c>rescheduled</c>, <c>partial_flush_error</c>).</param>
    /// <param name="lagMilliseconds">Задержка commit → confirm в миллисекундах (для <c>published</c>).</param>
    public void RecordMessage(string eventType, string outcome, double? lagMilliseconds = null)
    {
        var tags = new TagList
        {
            { "event_type", eventType },
            { "outcome", outcome }
        };

        messagesCounter.Add(1, tags);
        if (lagMilliseconds.HasValue)
        {
            publishLagMs.Record(Math.Max(0, lagMilliseconds.Value), tags);
        }
    }

    /// <summary>
    /// Фиксирует длительность удержания транзакции БД при ретрансляции пакета.
    /// </summary>
    /// <param name="durationMilliseconds">Длительность транзакции в миллисекундах.</param>
    public void RecordTransactionDuration(double durationMilliseconds) =>
        txDurationMs.Record(Math.Max(0, durationMilliseconds));

    /// <inheritdoc />
    public void Dispose() => meter.Dispose();
}

/// <summary>
/// Фоновый воркер доставки Transactional Outbox Inventory (<c>FOR UPDATE SKIP LOCKED</c>)
/// в Apache Kafka через <see cref="IOutboxTransport"/> с экспоненциальным backoff до 5 минут при сбоях брокера
/// и частичной фиксацией уже подтверждённых Kafka сообщений при обрыве в середине пакета.
/// </summary>
/// <param name="outboxTransactions">Фабрика транзакций PostgreSQL для блокировки и обновления outbox.</param>
/// <param name="transport">Транспорт подтверждённой доставки в Apache Kafka (<c>acks=all</c>).</param>
/// <param name="optionsMonitor">Динамические параметры воркера.</param>
/// <param name="clock">Источник времени UTC.</param>
/// <param name="logger">Структурированный журнал воркера.</param>
/// <param name="metrics">Опциональный сборщик метрик Outbox (если не передан — метрики не записываются).</param>
public sealed class InventoryOutboxWorkerService(
    IOutboxTransactionFactory outboxTransactions,
    IOutboxTransport transport,
    IOptionsMonitor<InventoryOutboxWorkerOptions> optionsMonitor,
    TimeProvider clock,
    ILogger<InventoryOutboxWorkerService> logger,
    InventoryOutboxMetrics? metrics = null) : BackgroundService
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
        var txStopwatch = Stopwatch.StartNew();
        await using var transaction = await outboxTransactions.BeginAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var messages = await transaction.ClaimUnpublishedAsync(options.BatchSize, now, cancellationToken);
        if (messages.Count == 0)
        {
            return 0;
        }

        metrics?.RecordBatchSize(messages.Count);

        var publishedCount = 0;
        var modifiedCount = 0;
        try
        {
            foreach (var message in messages)
            {
                var delivered = await transport.PublishAsync(message, cancellationToken);
                var confirmedAt = clock.GetUtcNow();
                if (delivered)
                {
                    publishedCount++;
                    modifiedCount++;
                    await transaction.SaveAsync(message with { PublishedAt = confirmedAt }, cancellationToken);
                    var lagMs = (confirmedAt - message.OccurredAt).TotalMilliseconds;
                    metrics?.RecordMessage(message.EventType, "published", lagMs);
                }
                else
                {
                    modifiedCount++;
                    var attempts = message.Attempts + 1;
                    var delay = ComputeBackoff(attempts);
                    await transaction.SaveAsync(
                        message with
                        {
                            Attempts = attempts,
                            NextAttemptAt = confirmedAt.Add(delay)
                        },
                        cancellationToken);
                    metrics?.RecordMessage(message.EventType, "rescheduled");
                }
            }
        }
        catch (Exception) when (modifiedCount > 0)
        {
            // Частичная фиксация уже подтверждённых Kafka сообщений до проброса ошибки:
            // исключает повторную публикацию успешно доставленного префикса пакета.
            await transaction.CommitAsync(CancellationToken.None);
            txStopwatch.Stop();
            metrics?.RecordTransactionDuration(txStopwatch.Elapsed.TotalMilliseconds);
            metrics?.RecordMessage("batch", "partial_flush_error");
            throw;
        }

        await transaction.CommitAsync(cancellationToken);
        txStopwatch.Stop();
        metrics?.RecordTransactionDuration(txStopwatch.Elapsed.TotalMilliseconds);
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

        services.TryAddSingleton<InventoryOutboxMetrics>();
        services.TryAddSingleton<InventoryOutboxWorkerService>();
        services.AddHostedService(provider => provider.GetRequiredService<InventoryOutboxWorkerService>());
        services.AddProductsFlowObservability(
            configuration,
            serviceName: "inventory-outbox-worker",
            activitySourceNames: [InventoryKafkaDiagnostics.SourceName],
            meterNames: [InventoryKafkaDiagnostics.SourceName, InventoryOutboxMetrics.MeterName]);

        return services;
    }
}
