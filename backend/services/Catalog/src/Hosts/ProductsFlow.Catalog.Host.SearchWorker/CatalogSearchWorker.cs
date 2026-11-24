using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Messaging.RabbitMq.Events;
using RabbitMQ.Client;

namespace ProductsFlow.Catalog.Host.SearchWorker;

/// <summary>
/// Фоновый процесс-потребитель событий <c>product.*.v2</c> и <c>user.*.v1</c> для поддержания поискового индекса OpenSearch.
/// Использует явный цикл переподключения (<c>AutomaticRecoveryEnabled = false</c>), manual ACK после индексации и Retry TTL → DLQ.
/// </summary>
public sealed class CatalogSearchWorker(
    IConnectionFactory connectionFactory,
    RabbitMqEventConsumerFactory consumers,
    CatalogSearchEventProcessor processor,
    IOptionsMonitor<CatalogSearchWorkerOptions> optionsMonitor,
    TimeProvider clock,
    ILogger<CatalogSearchWorker> logger) : BackgroundService
{
    private static readonly string[] RoutingKeys =
    [
        "product.*.v2",
        "user.registered.v1",
        "user.activated.v1",
        "user.deactivated.v1",
        "user.deleted.v1"
    ];

    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Завершается после первой успешной подписки на очередь поиска.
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
                CatalogSearchWorkerLog.Subscribed(logger, queue, options.MetricsPort);

                await subscription.Completion.WaitAsync(stoppingToken);
                if (!stoppingToken.IsCancellationRequested)
                {
                    CatalogSearchWorkerLog.ChannelClosed(logger);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                CatalogSearchWorkerLog.ReconnectScheduled(logger, exception.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(options.ReconnectDelaySeconds), clock, stoppingToken);
        }
    }
}
