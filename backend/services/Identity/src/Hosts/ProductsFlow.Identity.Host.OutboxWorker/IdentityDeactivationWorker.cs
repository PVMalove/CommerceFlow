using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Identity.Infrastructure.Deactivation;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Messaging.RabbitMq.Events;
using ProductsFlow.Messaging.RabbitMq.Outbox;
using RabbitMQ.Client;

namespace ProductsFlow.Identity.Host.OutboxWorker;

/// <summary>Публикует outbox Identity в RabbitMQ и применяет подтверждения барьера Catalog с ручным ACK.</summary>
public sealed partial class IdentityDeactivationWorker(
    IConnectionFactory connections,
    RabbitMqEventConsumerFactory consumers,
    RabbitMqOutboxTransportFactory transports,
    IOutboxTransactionFactory outbox,
    CatalogBarrierConfirmationHandler confirmations,
    IOptionsMonitor<IdentityOutboxWorkerOptions> options,
    TimeProvider clock,
    ILogger<IdentityDeactivationWorker> logger) : BackgroundService
{
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Первое успешное объявление очереди и запуск consumer.</summary>
    public Task Started => this.started.Task;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.CurrentValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await connections.CreateConnectionAsync(stoppingToken);
                var confirmationQueue = await consumers.DeclareAsync(connection, "identity",
                    OwnerBarrierProof.ConfirmationQueue, [], Topology.DefaultRetryStages, stoppingToken);
                var retryQueues = Topology.DefaultRetryStages.Keys.Select(stage => $"{confirmationQueue}.{stage}")
                    .ToArray();
                await using var subscription = await consumers.StartAsync(connection, confirmationQueue,
                    ConfirmAsync, retryQueues, stoppingToken);
                await using var transport = await transports.CreateWithRoutingAsync(connection,
                    eventType => eventType == OwnerBarrierProof.RequestEventType
                        ? (string.Empty, settings.CatalogOwnerQueue)
                        : (Outbox.EventsExchange, eventType),
                    stoppingToken);

                var publisher = new OutboxPublisher(outbox, transport, clock, batchSize: settings.BatchSize,
                    publishTimeout: TimeSpan.FromSeconds(2));
                this.started.TrySetResult();

                while (connection.IsOpen && transport.IsOpen && !subscription.Completion.IsCompleted)
                {
                    stoppingToken.ThrowIfCancellationRequested();
                    if (await publisher.RunBatchAsync(stoppingToken) == 0)
                    {
                        await Task.Delay(settings.PollInterval, clock, stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogReconnect(logger, exception.GetType().Name);
            }

            await Task.Delay(settings.ReconnectDelay, clock, stoppingToken);
        }
    }

    private async Task ConfirmAsync(IncomingEvent message, CancellationToken cancellationToken) =>
        _ = await confirmations.ApplyConfirmationAsync(message, cancellationToken);

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning,
        Message = "Identity outbox worker reconnect scheduled ({ErrorType})")]
    private static partial void LogReconnect(ILogger logger, string errorType);
}
