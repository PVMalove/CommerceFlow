using System.ComponentModel.DataAnnotations;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Observability.Core;
using ProductsFlow.Observability.Core.Maintenance;
using ProductsFlow.Support.Application;
using ProductsFlow.Support.Persistence.Postgres;
using ProductsFlow.Support.Telegram;

namespace ProductsFlow.Support.Host.TelegramWorker;

/// <summary>
/// Параметры Telegram-воркера Support.
/// Поддерживает горизонтально масштабируемый режим <c>Webhook</c> (2+ реплики, <c>RollingUpdate</c>, чтение из PostgreSQL-очереди
/// через <c>FOR UPDATE SKIP LOCKED</c>) и резервный режим <c>Polling</c> для локальной разработки (<c>replicas: 1</c>).
/// </summary>
public sealed class SupportTelegramWorkerOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "SupportTelegramWorker";

    /// <summary>
    /// Режим приёма обновлений Telegram: <c>Webhook</c> (рекомендуется для продакшена, 2+ реплики) либо <c>Polling</c> (локально).
    /// </summary>
    [Required]
    public string DeliveryMode { get; set; } = "Webhook";

    /// <summary>
    /// Интервал опроса PostgreSQL-очереди webhook-обновлений при пустой очереди в миллисекундах.
    /// </summary>
    [Range(100, 60_000)]
    public int WebhookPollIntervalMs { get; set; } = 500;

    /// <summary>
    /// Размер пакета webhook-обновлений на один цикл обработки.
    /// </summary>
    [Range(1, 200)]
    public int WebhookBatchSize { get; set; } = 16;

    /// <summary>
    /// Интервал опроса исходящих уведомлений в Telegram в миллисекундах.
    /// </summary>
    [Range(250, 60_000)]
    public int NotificationPollIntervalMs { get; set; } = 1500;

    /// <summary>
    /// Пауза перед повтором long-polling после сетевой ошибки в секундах.
    /// </summary>
    [Range(1, 60)]
    public int RetryDelaySeconds { get; set; } = 3;

    /// <summary>
    /// Признак работы в горизонтально масштабируемом режиме <c>Webhook</c>.
    /// </summary>
    public bool IsWebhookMode => string.Equals(DeliveryMode, "Webhook", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Порт обработчика одного входящего обновления Telegram (<c>/link</c>, текст или голосовое обращение).
/// </summary>
public interface ISupportTelegramUpdateHandler
{
    /// <summary>
    /// Обрабатывает одно обновление из Telegram Bot API.
    /// </summary>
    /// <param name="update">Входящее обновление.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task HandleUpdateAsync(TelegramBotUpdate update, CancellationToken cancellationToken = default);
}

/// <summary>
/// Порт диспетчера исходящих уведомлений пользователям Telegram.
/// </summary>
public interface ISupportTelegramNotificationDispatcher
{
    /// <summary>
    /// Отправляет пакет ожидающих уведомлений в Telegram.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Количество отправленных уведомлений.</returns>
    Task<int> DispatchPendingAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// OpenTelemetry-метрики хоста <c>ProductsFlow.Support.Host.TelegramWorker</c>.
/// </summary>
public sealed class SupportTelegramWorkerMetrics : IDisposable
{
    /// <summary>
    /// Имя <see cref="Meter"/> для подключения в OpenTelemetry / Prometheus.
    /// </summary>
    public const string MeterName = "ProductsFlow.Support.TelegramWorker";

    private readonly Meter meter;
    private readonly Counter<long> updatesProcessed;
    private readonly Counter<long> notificationsSent;

    /// <summary>
    /// Инициализирует счётчики входящих обновлений и исходящих уведомлений Telegram.
    /// </summary>
    public SupportTelegramWorkerMetrics()
    {
        this.meter = new Meter(MeterName, "1.0.0");
        this.updatesProcessed = this.meter.CreateCounter<long>(
            "support.telegram.updates",
            "{update}",
            "Количество обработанных входящих обновлений Telegram Bot API.");
        this.notificationsSent = this.meter.CreateCounter<long>(
            "support.telegram.notifications_sent",
            "{notification}",
            "Количество отправленных исходящих уведомлений Telegram.");
    }

    /// <summary>
    /// Фиксирует обработку одного обновления Telegram.
    /// </summary>
    public void RecordUpdateProcessed() => this.updatesProcessed.Add(1);

    /// <summary>
    /// Фиксирует отправку пакета уведомлений Telegram.
    /// </summary>
    /// <param name="count">Количество отправленных уведомлений.</param>
    public void RecordNotificationsSent(int count)
    {
        if (count > 0)
        {
            this.notificationsSent.Add(count);
        }
    }

    /// <inheritdoc />
    public void Dispose() => this.meter.Dispose();
}

/// <summary>
/// Структурированные журналы <c>ProductsFlow.Support.Host.TelegramWorker</c> через <c>[LoggerMessage]</c>.
/// </summary>
internal static partial class SupportTelegramWorkerLog
{
    [LoggerMessage(EventId = 7621, Level = LogLevel.Information, Message = "Support Telegram polling disabled (empty BotToken)")]
    internal static partial void PollingDisabled(ILogger logger);

    [LoggerMessage(EventId = 7622, Level = LogLevel.Warning, Message = "Support Telegram polling failed; retrying in {DelaySeconds}s")]
    internal static partial void PollingFailed(ILogger logger, Exception exception, int delaySeconds);

    [LoggerMessage(EventId = 7623, Level = LogLevel.Warning, Message = "Support Telegram notification dispatch failed; retrying on next tick")]
    internal static partial void NotificationDispatchFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 7624, Level = LogLevel.Warning, Message = "Support Telegram reply delivery failed for chat {ChatId}")]
    internal static partial void ReplyDeliveryFailed(ILogger logger, Exception exception, long chatId);

    [LoggerMessage(EventId = 7625, Level = LogLevel.Warning, Message = "Support Telegram notification transient failure for intake {IntakeId} (attempt {Attempt})")]
    internal static partial void NotificationTransientFailure(ILogger logger, Exception exception, Guid intakeId, int attempt);

    [LoggerMessage(EventId = 7626, Level = LogLevel.Information, Message = "Support Telegram long-polling skipped because DeliveryMode=Webhook (horizontally scalable mode)")]
    internal static partial void PollingSkippedInWebhookMode(ILogger logger);

    [LoggerMessage(EventId = 7627, Level = LogLevel.Warning, Message = "Support Telegram webhook update {UpdateId} processing failed (attempt {Attempt}); rescheduling")]
    internal static partial void WebhookUpdateFailed(ILogger logger, Exception exception, long updateId, int attempt);
}

/// <summary>
/// Одноэкземплярный фоновый сервис long-polling Telegram (<c>getUpdates</c>) со строгим порядком <c>UpdateId</c>.
/// </summary>
/// <param name="scopes">Фабрика DI-областей на каждое обновление.</param>
/// <param name="botClient">HTTP-клиент Telegram Bot API.</param>
/// <param name="optionsMonitor">Динамические параметры воркера.</param>
/// <param name="clock">Источник времени UTC.</param>
/// <param name="metrics">Метрики Telegram-воркера.</param>
/// <param name="logger">Структурированный журнал.</param>
public sealed class SupportTelegramPollingService(
    IServiceScopeFactory scopes,
    ISupportTelegramBotClient botClient,
    IOptionsMonitor<SupportTelegramWorkerOptions> optionsMonitor,
    TimeProvider clock,
    SupportTelegramWorkerMetrics metrics,
    ILogger<SupportTelegramPollingService> logger) : BackgroundService
{
    /// <summary>
    /// Текущее смещение <c>offset</c> для следующего вызова <c>getUpdates</c>.
    /// </summary>
    internal long CurrentOffset { get; private set; }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (optionsMonitor.CurrentValue.IsWebhookMode)
        {
            SupportTelegramWorkerLog.PollingSkippedInWebhookMode(logger);
            return;
        }

        if (!botClient.IsEnabled)
        {
            SupportTelegramWorkerLog.PollingDisabled(logger);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PollOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                var delaySeconds = optionsMonitor.CurrentValue.RetryDelaySeconds;
                SupportTelegramWorkerLog.PollingFailed(logger, exception, delaySeconds);
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), clock, stoppingToken);
            }
        }
    }

    internal async Task<int> PollOnceAsync(CancellationToken cancellationToken = default)
    {
        if (!botClient.IsEnabled)
        {
            return 0;
        }

        var updates = await botClient.GetUpdatesAsync(CurrentOffset, cancellationToken);
        var processed = 0;
        foreach (var update in updates.OrderBy(item => item.UpdateId))
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider
                .GetRequiredService<ISupportTelegramUpdateHandler>()
                .HandleUpdateAsync(update, cancellationToken);
            CurrentOffset = update.UpdateId + 1;
            metrics.RecordUpdateProcessed();
            processed++;
        }

        return processed;
    }
}

/// <summary>
/// Фоновый сервис периодической доставки исходящих уведомлений пользователям Telegram.
/// </summary>
/// <param name="scopes">Фабрика DI-областей.</param>
/// <param name="botClient">HTTP-клиент Telegram Bot API.</param>
/// <param name="optionsMonitor">Динамические параметры воркера.</param>
/// <param name="clock">Источник времени UTC.</param>
/// <param name="metrics">Метрики Telegram-воркера.</param>
/// <param name="logger">Структурированный журнал.</param>
public sealed class SupportTelegramNotificationService(
    IServiceScopeFactory scopes,
    ISupportTelegramBotClient botClient,
    IOptionsMonitor<SupportTelegramWorkerOptions> optionsMonitor,
    TimeProvider clock,
    SupportTelegramWorkerMetrics metrics,
    ILogger<SupportTelegramNotificationService> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!botClient.IsEnabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(
            TimeSpan.FromMilliseconds(optionsMonitor.CurrentValue.NotificationPollIntervalMs),
            clock);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await DispatchOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                SupportTelegramWorkerLog.NotificationDispatchFailed(logger, exception);
            }
        }
    }

    internal async Task<int> DispatchOnceAsync(CancellationToken cancellationToken = default)
    {
        if (!botClient.IsEnabled)
        {
            return 0;
        }

        await using var scope = scopes.CreateAsyncScope();
        var sent = await scope.ServiceProvider
            .GetRequiredService<ISupportTelegramNotificationDispatcher>()
            .DispatchPendingAsync(cancellationToken);
        metrics.RecordNotificationsSent(sent);
        return sent;
    }
}

/// <summary>
/// Модульная регистрация хоста <c>ProductsFlow.Support.Host.TelegramWorker</c> (изолирован от MinIO/Whisper,
/// Redis Streams/PubSub и HTTP-клиента Identity).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует граф зависимостей Telegram-воркера Support.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddSupportTelegramWorker(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<SupportTelegramWorkerOptions>()
            .Bind(configuration.GetSection(SupportTelegramWorkerOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSupportApplication();
        services.AddSupportPostgresPersistence(configuration);
        services.AddSupportTelegramClient(configuration);
        services.TryAddScoped<ISupportTelegramUpdateHandler, PostgresSupportTelegramUpdateHandler>();
        services.TryAddScoped<ISupportTelegramNotificationDispatcher, PostgresSupportTelegramNotificationDispatcher>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ProductsFlow.Kernel.Platform.Outbox.IOutboxRetentionPruner, SupportTelegramWebhookRetentionPruner>());
        services.AddOutboxRetentionCleanup(configuration);
        services.TryAddSingleton<SupportTelegramWorkerMetrics>();
        services.TryAddSingleton<SupportTelegramPollingService>();
        services.TryAddSingleton<SupportTelegramWebhookConsumerService>();
        services.TryAddSingleton<SupportTelegramNotificationService>();
        services.AddHostedService(sp => sp.GetRequiredService<SupportTelegramPollingService>());
        services.AddHostedService(sp => sp.GetRequiredService<SupportTelegramWebhookConsumerService>());
        services.AddHostedService(sp => sp.GetRequiredService<SupportTelegramNotificationService>());

        services.AddProductsFlowObservability(
            configuration,
            serviceName: "support-telegram-worker",
            meterNames: [SupportTelegramWorkerMetrics.MeterName]);

        return services;
    }
}
