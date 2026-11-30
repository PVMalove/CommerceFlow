using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Messaging.RabbitMq;
using ProductsFlow.Observability.Core;
using ProductsFlow.Observability.Core.Maintenance;
using ProductsFlow.Support.Application;
using ProductsFlow.Support.Persistence.Postgres;
using ProductsFlow.Support.Realtime.Redis;

namespace ProductsFlow.Support.Host.TicketWorker;

/// <summary>
/// Параметры масштабируемого воркера тикетов, RabbitMQ Outbox и каскадного удаления пользователей.
/// </summary>
public sealed class SupportTicketWorkerOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "SupportTicketWorker";

    /// <summary>
    /// Включает фоновый цикл ретрансляции Outbox.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Интервал опроса Outbox-таблицы доменных событий при пустой очереди в миллисекундах.
    /// </summary>
    [Range(100, 60_000)]
    public int OutboxPollIntervalMs { get; set; } = 1000;

    /// <summary>
    /// Размер пакета Outbox на один цикл обработки.
    /// </summary>
    [Range(1, 500)]
    public int OutboxBatchSize { get; set; } = 50;

    /// <summary>
    /// Пауза перед повтором цикла после ошибки подключения к БД или брокеру в секундах.
    /// </summary>
    [Range(1, 120)]
    public int ReconnectDelaySeconds { get; set; } = 3;
}

/// <summary>
/// OpenTelemetry-метрики хоста <c>ProductsFlow.Support.Host.TicketWorker</c>.
/// </summary>
public sealed class SupportTicketWorkerMetrics : IDisposable
{
    /// <summary>
    /// Имя <see cref="Meter"/> для подключения в OpenTelemetry / Prometheus.
    /// </summary>
    public const string MeterName = "ProductsFlow.Support.TicketWorker";

    private readonly Meter meter;
    private readonly Counter<long> outboxPublished;
    private readonly Counter<long> outboxRescheduled;

    /// <summary>
    /// Инициализирует счётчики ретрансляции Outbox Support.
    /// </summary>
    public SupportTicketWorkerMetrics()
    {
        this.meter = new Meter(MeterName, "1.0.0");
        this.outboxPublished = this.meter.CreateCounter<long>(
            "support.outbox.published",
            "{message}",
            "Количество успешно опубликованных событий Support из Transactional Outbox.");
        this.outboxRescheduled = this.meter.CreateCounter<long>(
            "support.outbox.rescheduled",
            "{message}",
            "Количество событий Support, отложенных на повторную отправку с backoff.");
    }

    /// <summary>
    /// Фиксирует итог пакета ретрансляции Outbox.
    /// </summary>
    /// <param name="published">Количество доставленных сообщений.</param>
    /// <param name="rescheduled">Количество отложенных сообщений.</param>
    public void RecordOutboxBatch(int published, int rescheduled)
    {
        if (published > 0)
        {
            this.outboxPublished.Add(published);
        }

        if (rescheduled > 0)
        {
            this.outboxRescheduled.Add(rescheduled);
        }
    }

    /// <inheritdoc />
    public void Dispose() => this.meter.Dispose();
}

/// <summary>
/// Парсер события удаления пользователя <c>user.deleted.v1</c> с защитой от больших и глубоких JSON-нагрузок.
/// </summary>
public static class SupportIdentityDeletionParser
{
    /// <summary>
    /// Максимально допустимый размер полезной нагрузки события <c>user.deleted.v1</c> в байтах.
    /// </summary>
    public const int MaxPayloadBytes = 65_536;

    /// <summary>
    /// Извлекает непустой <c>user_id</c> (или совместимый <c>id</c>) из полезной нагрузки <c>user.deleted.v1</c>.
    /// </summary>
    /// <param name="eventType">Версионированный тип события.</param>
    /// <param name="body">Сырое тело JSON.</param>
    /// <returns>Идентификатор удалённого пользователя.</returns>
    /// <exception cref="InvalidDataException">Неверный тип события, превышен лимит размера или отсутствует валидный GUID.</exception>
    public static Guid ParseUserId(string eventType, ReadOnlyMemory<byte> body)
    {
        if (!string.Equals(eventType, "user.deleted.v1", StringComparison.Ordinal) || body.Length > MaxPayloadBytes)
        {
            throw new InvalidDataException("Unexpected Identity deletion event or oversized payload.");
        }

        using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !(root.TryGetProperty("user_id", out var idElement) || root.TryGetProperty("id", out idElement))
            || idElement.ValueKind != JsonValueKind.String
            || !idElement.TryGetGuid(out var userId)
            || userId == Guid.Empty)
        {
            throw new InvalidDataException("Identity deletion event does not contain a valid user_id.");
        }

        return userId;
    }
}

/// <summary>
/// Структурированные журналы <c>ProductsFlow.Support.Host.TicketWorker</c> через <c>[LoggerMessage]</c>.
/// </summary>
internal static partial class SupportTicketWorkerLog
{
    [LoggerMessage(EventId = 7601, Level = LogLevel.Information, Message = "Support outbox batch completed: published={PublishedCount}, rescheduled={RescheduledCount}")]
    internal static partial void OutboxBatchCompleted(ILogger logger, int publishedCount, int rescheduledCount);

    [LoggerMessage(EventId = 7602, Level = LogLevel.Warning, Message = "Support outbox relay cycle failed; retrying in {DelaySeconds}s")]
    internal static partial void OutboxRelayFailed(ILogger logger, Exception exception, int delaySeconds);

    [LoggerMessage(EventId = 7603, Level = LogLevel.Information, Message = "Support TicketWorker outbox relay running in idle mode (no outbox transport wired)")]
    internal static partial void OutboxTransportNotConfigured(ILogger logger);

    [LoggerMessage(EventId = 7604, Level = LogLevel.Warning, Message = "Support TicketWorker RabbitMQ outbox transport publish failed")]
    internal static partial void OutboxTransportFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 7605, Level = LogLevel.Warning, Message = "Support TicketWorker ready intake cycle failed; retrying in {DelaySeconds}s")]
    internal static partial void IntakeCycleFailed(ILogger logger, Exception exception, int delaySeconds);

    [LoggerMessage(EventId = 7606, Level = LogLevel.Warning, Message = "Support TicketWorker failed to publish Redis board.changed signal")]
    internal static partial void BoardPublishFailed(ILogger logger, Exception exception);
}

/// <summary>
/// Фоновый воркер ретрансляции Transactional Outbox Support с экспоненциальным backoff до 5 минут.
/// </summary>
/// <param name="optionsMonitor">Динамические параметры воркера.</param>
/// <param name="clock">Источник времени UTC.</param>
/// <param name="metrics">Метрики воркера.</param>
/// <param name="logger">Структурированный журнал.</param>
/// <param name="outboxTransactions">Опциональная фабрика транзакций PostgreSQL Outbox.</param>
/// <param name="transport">Опциональный транспорт публикации событий.</param>
public sealed class SupportTicketOutboxRelayService(
    IOptionsMonitor<SupportTicketWorkerOptions> optionsMonitor,
    TimeProvider clock,
    SupportTicketWorkerMetrics metrics,
    ILogger<SupportTicketOutboxRelayService> logger,
    IOutboxTransactionFactory? outboxTransactions = null,
    IOutboxTransport? transport = null) : BackgroundService
{
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PartialFlushTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PerMessageLeaseBudget = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan BaseLeaseMargin = TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (outboxTransactions is null || transport is null)
        {
            SupportTicketWorkerLog.OutboxTransportNotConfigured(logger);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var options = optionsMonitor.CurrentValue;
            if (!options.Enabled)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(options.OutboxPollIntervalMs), clock, stoppingToken);
                continue;
            }

            try
            {
                var processed = await ProcessBatchAsync(stoppingToken);
                if (processed == 0)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(options.OutboxPollIntervalMs), clock, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                SupportTicketWorkerLog.OutboxRelayFailed(logger, exception, options.ReconnectDelaySeconds);
                await Task.Delay(TimeSpan.FromSeconds(options.ReconnectDelaySeconds), clock, stoppingToken);
            }
        }
    }

    internal async Task<int> ProcessBatchAsync(CancellationToken cancellationToken = default)
    {
        if (outboxTransactions is null || transport is null)
        {
            return 0;
        }

        var options = optionsMonitor.CurrentValue;
        if (outboxTransactions is ILeasedOutbox leases)
        {
            return await ProcessLeasedBatchAsync(leases, options, cancellationToken);
        }

        await using var transaction = await outboxTransactions.BeginAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var messages = await transaction.ClaimUnpublishedAsync(options.OutboxBatchSize, now, cancellationToken);
        if (messages.Count == 0)
        {
            return 0;
        }

        var publishedCount = 0;
        var updated = new List<OutboxMessage>(messages.Count);
        foreach (var message in messages)
        {
            var delivered = await transport.PublishAsync(message, cancellationToken);
            if (delivered)
            {
                publishedCount++;
                updated.Add(message with { PublishedAt = clock.GetUtcNow() });
            }
            else
            {
                var attempts = message.Attempts + 1;
                var delay = ComputeBackoff(attempts);
                updated.Add(
                    message with
                    {
                        Attempts = attempts,
                        NextAttemptAt = clock.GetUtcNow().Add(delay)
                    });
            }
        }

        await transaction.SaveBatchAsync(updated, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var rescheduled = messages.Count - publishedCount;
        metrics.RecordOutboxBatch(publishedCount, rescheduled);
        SupportTicketWorkerLog.OutboxBatchCompleted(logger, publishedCount, rescheduled);
        return publishedCount;
    }

    private async Task<int> ProcessLeasedBatchAsync(
        ILeasedOutbox leases,
        SupportTicketWorkerOptions options,
        CancellationToken cancellationToken)
    {
        var leaseId = Guid.NewGuid();
        var now = clock.GetUtcNow();
        var leaseUntil = now + (PerMessageLeaseBudget * options.OutboxBatchSize) + BaseLeaseMargin;

        var messages = await leases.ClaimAsync(options.OutboxBatchSize, now, leaseId, leaseUntil, cancellationToken);
        if (messages.Count == 0)
        {
            return 0;
        }

        var publishedCount = 0;
        var completed = new List<OutboxMessage>(messages.Count);
        var interrupted = false;
        try
        {
            foreach (var message in messages)
            {
                var delivered = await transport!.PublishAsync(message, cancellationToken);
                if (delivered)
                {
                    publishedCount++;
                    completed.Add(message with { PublishedAt = clock.GetUtcNow(), NextAttemptAt = null });
                }
                else
                {
                    var attempts = message.Attempts + 1;
                    var delay = ComputeBackoff(attempts);
                    completed.Add(
                        message with
                        {
                            Attempts = attempts,
                            NextAttemptAt = clock.GetUtcNow().Add(delay)
                        });
                }
            }
        }
        catch
        {
            interrupted = true;
            throw;
        }
        finally
        {
            if (completed.Count > 0)
            {
                if (interrupted)
                {
                    using var flushTimeout = new CancellationTokenSource(PartialFlushTimeout);
                    try
                    {
                        await leases.CompleteAsync(leaseId, completed, flushTimeout.Token);
                    }
                    catch
                    {
                        // Не маскируем исходную причину прерывания публикации; подтверждённые события дедуплицируются консьюмерами.
                    }
                }
                else
                {
                    await leases.CompleteAsync(leaseId, completed, cancellationToken);
                }
            }
        }

        var rescheduled = messages.Count - publishedCount;
        metrics.RecordOutboxBatch(publishedCount, rescheduled);
        SupportTicketWorkerLog.OutboxBatchCompleted(logger, publishedCount, rescheduled);
        return publishedCount;
    }

    internal static TimeSpan ComputeBackoff(int attempts)
    {
        var seconds = Math.Min(Math.Pow(2, Math.Clamp(attempts, 1, 10)), MaxBackoff.TotalSeconds);
        return TimeSpan.FromSeconds(seconds);
    }
}

/// <summary>
/// Модульная регистрация хоста <c>ProductsFlow.Support.Host.TicketWorker</c> (масштабируется горизонтально 2+ реплики,
/// изолирован от Telegram Bot API, MinIO/Whisper и HTTP-клиента Identity).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует граф зависимостей воркера тикетов Support.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddSupportTicketWorker(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<SupportTicketWorkerOptions>()
            .Bind(configuration.GetSection(SupportTicketWorkerOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<SupportTicketRabbitMqOptions>()
            .Bind(configuration.GetSection(SupportTicketRabbitMqOptions.SectionName));

        services.AddSupportApplication();
        services.AddSupportPostgresPersistence(configuration);
        services.AddSupportRedisRealtime(configuration);
        services.AddRabbitMqOutboxTransport();
        services.TryAddSingleton<IOutboxTransactionFactory, SupportPostgresOutboxTransactionFactory>();
        services.TryAddSingleton<IOutboxTransport, SupportRabbitMqOutboxTransport>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IOutboxRetentionPruner, ProductsFlow.Persistence.Postgres.Outbox.PostgresOutboxRetentionPruner>(provider =>
            new ProductsFlow.Persistence.Postgres.Outbox.PostgresOutboxRetentionPruner(
                cancellationToken => provider.GetRequiredService<ISupportPostgresConnectionFactory>().OpenConnectionAsync(cancellationToken),
                "support.outbox_messages")));
        services.AddOutboxRetentionCleanup(configuration);
        services.TryAddSingleton<SupportTicketWorkerMetrics>();
        services.TryAddSingleton<SupportTicketOutboxRelayService>();
        services.TryAddSingleton<SupportReadyIntakeProcessorService>();
        services.AddHostedService(sp => sp.GetRequiredService<SupportTicketOutboxRelayService>());
        services.AddHostedService(sp => sp.GetRequiredService<SupportReadyIntakeProcessorService>());

        services.AddProductsFlowObservability(
            configuration,
            serviceName: "support-ticket-worker",
            meterNames: [SupportTicketWorkerMetrics.MeterName]);

        return services;
    }
}
