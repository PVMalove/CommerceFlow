using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Support.Persistence.Postgres;
using ProductsFlow.Support.Telegram;

namespace ProductsFlow.Support.Host.TelegramWorker;

/// <summary>
/// Горизонтально масштабируемый фоновый консьюмер входящих Telegram Webhook-обновлений из PostgreSQL
/// (<c>support.telegram_webhook_updates</c>, <c>FOR UPDATE SKIP LOCKED</c>).
/// Активируется при <c>SupportTelegramWorker:DeliveryMode = "Webhook"</c>, устраняя ограничение <c>replicas: 1</c>.
/// </summary>
/// <param name="scopes">Фабрика DI-областей на каждое обновление.</param>
/// <param name="webhookStore">Долговечная очередь webhook-обновлений PostgreSQL.</param>
/// <param name="optionsMonitor">Динамические параметры Telegram-воркера.</param>
/// <param name="clock">Источник времени UTC.</param>
/// <param name="metrics">Метрики Telegram-воркера.</param>
/// <param name="logger">Структурированный журнал.</param>
public sealed class SupportTelegramWebhookConsumerService(
    IServiceScopeFactory scopes,
    ISupportTelegramWebhookStore webhookStore,
    IOptionsMonitor<SupportTelegramWorkerOptions> optionsMonitor,
    TimeProvider clock,
    SupportTelegramWorkerMetrics metrics,
    ILogger<SupportTelegramWebhookConsumerService> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        MaxDepth = 16
    };

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!optionsMonitor.CurrentValue.IsWebhookMode)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var processed = await ProcessBatchAsync(stoppingToken);
                if (processed == 0)
                {
                    await Task.Delay(
                        TimeSpan.FromMilliseconds(optionsMonitor.CurrentValue.WebhookPollIntervalMs),
                        clock,
                        stoppingToken);
                }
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

    internal async Task<int> ProcessBatchAsync(CancellationToken cancellationToken = default)
    {
        var batch = await webhookStore.ClaimBatchAsync(
            optionsMonitor.CurrentValue.WebhookBatchSize,
            cancellationToken);
        if (batch.Count == 0)
        {
            return 0;
        }

        var processedCount = 0;
        foreach (var item in batch)
        {
            try
            {
                var update = JsonSerializer.Deserialize<TelegramBotUpdate>(item.PayloadJson, JsonOptions);
                if (update is not null)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider
                        .GetRequiredService<ISupportTelegramUpdateHandler>()
                        .HandleUpdateAsync(update, cancellationToken);
                }

                await webhookStore.MarkProcessedAsync(item.UpdateId, item.LeaseId, cancellationToken);
                metrics.RecordUpdateProcessed();
                processedCount++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                var attempts = item.Attempts + 1;
                var backoffSeconds = Math.Min(Math.Pow(2, Math.Clamp(attempts, 1, 6)), 60d);
                SupportTelegramWorkerLog.WebhookUpdateFailed(logger, exception, item.UpdateId, attempts);
                await webhookStore.RescheduleAsync(
                    item.UpdateId,
                    item.LeaseId,
                    attempts,
                    clock.GetUtcNow().AddSeconds(backoffSeconds),
                    cancellationToken);
            }
        }

        return processedCount;
    }
}
