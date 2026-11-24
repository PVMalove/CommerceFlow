using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Messaging.RabbitMq.Events;
using RabbitMQ.Client;

namespace ProductsFlow.Catalog.Host.ReadModelWorker;

/// <summary>
/// Выделенный фоновый хост (6-й хост Catalog), подписывающийся на события всех 4 микросервисов
/// (<c>product.*.v2</c>, <c>user.*.v1</c>, <c>inventory.*.v1</c>, <c>order.completed.v1</c>)
/// и материализующий их в кросс-сервисную PostgreSQL Read-Model БД (<c>catalog_product_cards</c>).
/// </summary>
public sealed class CatalogReadModelWorker(
    IConnectionFactory connectionFactory,
    RabbitMqEventConsumerFactory consumers,
    CatalogReadModelEventProcessor processor,
    IOptionsMonitor<CatalogReadModelWorkerOptions> optionsMonitor,
    TimeProvider clock,
    ILogger<CatalogReadModelWorker> logger) : BackgroundService
{
    private static readonly string[] RoutingKeys =
    [
        "product.*.v2",
        "user.*.v1",
        "inventory.*.v1",
        "order.completed.v1"
    ];

    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Завершается после первой успешной подписки на очередь кросс-сервисной витрины.
    /// </summary>
    public Task Started => this.started.Task;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var options = optionsMonitor.CurrentValue;
            try
            {
                await using var connection = await connectionFactory.CreateConnectionAsync(stoppingToken);
                var queue = await consumers.DeclareAsync(
                    connection,
                    "catalog",
                    options.QueueName,
                    RoutingKeys,
                    options.RetryStages,
                    stoppingToken);

                var retries = new string[options.RetryStages.Count];
                var index = 0;
                foreach (var stage in options.RetryStages.Keys)
                {
                    retries[index++] = $"{queue}.{stage}";
                }

                await using var subscription = await consumers.StartAsync(
                    connection,
                    queue,
                    processor.ProcessAsync,
                    retries,
                    stoppingToken);

                this.started.TrySetResult();
                CatalogReadModelWorkerLog.Subscribed(logger, queue, options.MetricsPort);

                await subscription.Completion.WaitAsync(stoppingToken);
                if (!stoppingToken.IsCancellationRequested)
                {
                    CatalogReadModelWorkerLog.ChannelClosed(logger);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                CatalogReadModelWorkerLog.ReconnectScheduled(logger, exception.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(options.ReconnectDelaySeconds), clock, stoppingToken);
        }
    }
}
