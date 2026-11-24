using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Messaging.RabbitMq.Events;
using ProductsFlow.Messaging.RabbitMq.Outbox;
using RabbitMQ.Client;

namespace ProductsFlow.Catalog.OutboxWorker;

/// <summary>
/// Публикует outbox Catalog с подтверждениями брокера (Publisher Confirms) и восстанавливает закрытые подключения.
/// Заранее объявляет durable-очереди <c>catalog.search-events</c> и <c>catalog.read-model-events</c>, чтобы события не терялись до старта консьюмеров.
/// </summary>
/// <param name="connections">Фабрика подключений без автоматического восстановления.</param>
/// <param name="topology">DI-фабрика объявления durable-очередей проекций.</param>
/// <param name="transports">Фабрика выделенных каналов publisher confirms.</param>
/// <param name="publishers">Фабрика транзакционных издателей.</param>
/// <param name="optionsMonitor">Параметры подключения, опроса и восстановления.</param>
/// <param name="clock">Источник времени задержек.</param>
/// <param name="logger">Журнал жизненного цикла без строк подключения и содержимого событий.</param>
public sealed class CatalogOutboxWorker(
    IConnectionFactory connections,
    RabbitMqEventConsumerFactory topology,
    RabbitMqOutboxTransportFactory transports,
    CatalogOutboxPublisherFactory publishers,
    IOptionsMonitor<CatalogOutboxOptions> optionsMonitor,
    TimeProvider clock,
    ILogger<CatalogOutboxWorker> logger) : BackgroundService
{
    private static readonly string[] SearchRoutingKeys =
    [
        "product.*.v2",
        "user.registered.v1",
        "user.activated.v1",
        "user.deactivated.v1",
        "user.deleted.v1"
    ];

    private static readonly string[] ReadModelRoutingKeys =
    [
        "product.*.v2",
        "user.*.v1",
        "inventory.*.v1",
        "order.completed.v1"
    ];

    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Завершается после первого объявления топологии; не отражает текущую готовность после переподключения.
    /// </summary>
    public Task Started => this.started.Task;

    /// <inheritdoc />
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, optionsMonitor.CurrentValue.ParallelPublishers)
            .Select(_ => RunPublisherAsync(stoppingToken)));

    private async Task RunPublisherAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var options = optionsMonitor.CurrentValue;
            try
            {
                await using var connection = await connections.CreateConnectionAsync(stoppingToken);
                await topology.DeclareAsync(
                    connection,
                    "catalog",
                    "catalog.search-events",
                    SearchRoutingKeys,
                    Topology.DefaultRetryStages,
                    stoppingToken);
                await topology.DeclareAsync(
                    connection,
                    "catalog",
                    "catalog.read-model-events",
                    ReadModelRoutingKeys,
                    Topology.DefaultRetryStages,
                    stoppingToken);

                await using var transport = await transports.CreateWithRoutingAsync(
                    connection,
                    static eventType => eventType == OwnerBarrierProof.EventType
                        ? ("", OwnerBarrierProof.ConfirmationQueue)
                        : (Outbox.EventsExchange, eventType),
                    stoppingToken);
                var publisher = publishers.Create(transport);
                this.started.TrySetResult();
                CatalogOutboxWorkerLog.Connected(logger);

                while (connection.IsOpen && transport.IsOpen && !stoppingToken.IsCancellationRequested)
                {
                    if (await publisher.RunBatchAsync(stoppingToken) == 0)
                    {
                        await Task.Delay(optionsMonitor.CurrentValue.PollInterval, clock, stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                CatalogOutboxWorkerLog.ReconnectScheduled(logger, exception.GetType().Name);
            }

            await Task.Delay(options.ReconnectDelay, clock, stoppingToken);
        }
    }
}
