using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.OwnerProjection;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Messaging.RabbitMq.Events;
using RabbitMQ.Client;

namespace ProductsFlow.Catalog.Worker;

/// <summary>
/// Восстанавливает подключение и подписку Identity, не подтверждая доставку до завершения транзакции БД.
/// </summary>
/// <param name="connections">Фабрика подключений с восстановлением под управлением worker.</param>
/// <param name="consumers">DI-фабрика надёжных подписок.</param>
/// <param name="handler">Декорированный CQRS-обработчик inbox и проекции владельца.</param>
/// <param name="optionsMonitor">Параметры брокера и очередей повторов.</param>
/// <param name="clock">Часы задержки восстановления.</param>
/// <param name="logger">Журнал жизненного цикла без учётных данных и тела событий.</param>
public sealed class CatalogOwnerProjectionWorker(
    IConnectionFactory connections,
    RabbitMqEventConsumerFactory consumers,
    ICommandHandler<ApplyIdentityEventCommand> handler,
    IOptionsMonitor<CatalogWorkerOptions> optionsMonitor,
    TimeProvider clock,
    ILogger<CatalogOwnerProjectionWorker> logger) : BackgroundService
{
    private static readonly string[] RoutingKeys = ["user.*.v1"];
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Завершается после первой успешной подписки; не является текущим индикатором готовности после переподключения.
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
                await using var connection = await connections.CreateConnectionAsync(stoppingToken);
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

                await using var subscription =
                    await consumers.StartAsync(connection, queue, Consume, retries, stoppingToken);

                this.started.TrySetResult();
                CatalogOwnerProjectionWorkerLog.Subscribed(logger, queue);

                await subscription.Completion.WaitAsync(stoppingToken);
                if (!stoppingToken.IsCancellationRequested)
                {
                    CatalogOwnerProjectionWorkerLog.ChannelClosed(logger);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                CatalogOwnerProjectionWorkerLog.ReconnectScheduled(logger, exception.GetType().Name);
            }

            await Task.Delay(options.ReconnectDelay, clock, stoppingToken);
        }
    }

    private async Task Consume(IncomingEvent message, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(new ApplyIdentityEventCommand(message), cancellationToken);
        if (result.IsFailure)
        {
            CatalogOwnerProjectionWorkerLog.EventRejected(logger, result.Error.Code);
            throw new InvalidOperationException("Identity projection rejected the delivery.");
        }
    }
}
