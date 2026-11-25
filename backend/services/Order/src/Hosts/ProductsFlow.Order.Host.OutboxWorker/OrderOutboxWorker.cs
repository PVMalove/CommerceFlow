using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Order.Host.OutboxWorker;

/// <summary>
/// Фоновый воркер доставки Transactional Outbox Order (<c>FOR UPDATE SKIP LOCKED</c>)
/// в Apache Kafka через <see cref="IOutboxTransport"/> (<c>OrderKafkaOutboxTransport</c>) с экспоненциальным backoff при сбоях брокера.
/// </summary>
/// <param name="outboxTransactions">Фабрика транзакций PostgreSQL для блокировки и обновления outbox.</param>
/// <param name="transport">Транспорт подтверждённой доставки в Apache Kafka (<c>acks=all</c>).</param>
/// <param name="optionsMonitor">Динамические параметры размера пакета и интервалов опроса.</param>
/// <param name="clock">Источник времени для меток публикации и расчёта backoff.</param>
/// <param name="logger">Журнал жизненного цикла без строк подключения и секретов.</param>
public sealed class OrderOutboxWorker(
    IOutboxTransactionFactory outboxTransactions,
    IOutboxTransport transport,
    IOptionsMonitor<OrderOutboxWorkerOptions> optionsMonitor,
    TimeProvider clock,
    ILogger<OrderOutboxWorker> logger) : BackgroundService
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
                OrderOutboxWorkerLog.RelayCycleFailed(logger, exception, options.ReconnectDelaySeconds);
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
                await transaction.SaveAsync(
                    message with { PublishedAt = clock.GetUtcNow() },
                    cancellationToken);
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
        OrderOutboxWorkerLog.BatchCompleted(logger, publishedCount, messages.Count - publishedCount);
        return publishedCount;
    }

    private static TimeSpan ComputeBackoff(int attempts)
    {
        var seconds = Math.Min(Math.Pow(2, Math.Clamp(attempts, 1, 10)), MaxBackoff.TotalSeconds);
        return TimeSpan.FromSeconds(seconds);
    }
}
