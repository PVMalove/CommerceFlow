using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Order.Messaging.Kafka;

namespace ProductsFlow.Order.Host.OutboxWorker;

/// <summary>
/// Структурный каркас фонового воркера доставки transactional outbox Order (<c>FOR UPDATE SKIP LOCKED</c>)
/// в топики Apache Kafka через контракт <see cref="IOrderEventProducer"/> с ключом партиционирования по <c>OrderId</c>.
/// </summary>
/// <param name="outboxTransactions">Фабрика транзакций PostgreSQL для блокировки и обновления outbox.</param>
/// <param name="eventProducer">Контракт публикации конвертов событий в Kafka.</param>
/// <param name="optionsMonitor">Динамические параметры размера пакета и интервалов опроса.</param>
/// <param name="clock">Источник времени для меток публикации и задержек.</param>
/// <param name="logger">Журнал жизненного цикла без строк подключения и секретов.</param>
public sealed class OrderOutboxWorker(
    IOutboxTransactionFactory outboxTransactions,
    IOrderEventProducer eventProducer,
    IOptionsMonitor<OrderOutboxWorkerOptions> optionsMonitor,
    TimeProvider clock,
    ILogger<OrderOutboxWorker> logger) : BackgroundService
{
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
                var published = await ProcessBatchAsync(stoppingToken);
                if (published == 0)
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
                logger.LogWarning(
                    exception,
                    "Order outbox relay cycle failed; retrying after {ReconnectDelaySeconds}s.",
                    options.ReconnectDelaySeconds);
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

        foreach (var message in messages)
        {
            var payloadJson = JsonSerializer.Serialize(message.Payload);
            var envelope = new OrderKafkaEnvelope(
                Guid.NewGuid(),
                message.EventType,
                message.AggregateId,
                payloadJson,
                message.OccurredAt,
                message.TraceContext);

            await eventProducer.PublishAsync(envelope, cancellationToken);
            await transaction.SaveAsync(
                message with { PublishedAt = clock.GetUtcNow() },
                cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return messages.Count;
    }
}
