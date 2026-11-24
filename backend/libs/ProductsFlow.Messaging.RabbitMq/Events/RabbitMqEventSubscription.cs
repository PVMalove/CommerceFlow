using Microsoft.Extensions.Logging;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Messaging.RabbitMq.Consumers;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace ProductsFlow.Messaging.RabbitMq.Events;

/// <summary>
/// Последовательно обрабатывает события с ACK после commit и подтверждёнными очередями повторов.
/// </summary>
internal sealed class RabbitMqEventSubscription : IRabbitMqEventSubscription
{
    private readonly IChannel consumerChannel;
    private readonly IChannel publisherChannel;
    private readonly CancellationTokenSource lifetime;
    private readonly MessageConsumer pipeline;
    private readonly RabbitMqEventTracing tracing;
    private readonly ILogger<RabbitMqEventSubscription> logger;
    private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? consumerTag;

    /// <summary>
    /// Связывает выделенные каналы и DI-сервисы подписки.
    /// </summary>
    /// <param name="consumerChannel">Канал доставок и подтверждений.</param>
    /// <param name="publisherChannel">Канал подтверждаемой публикации повторов.</param>
    /// <param name="lifetime">Отмена обработки при освобождении подписки.</param>
    /// <param name="pipeline">Общий конвейер повторов и dead-letter.</param>
    /// <param name="tracing">Восстановление контекста трассировки.</param>
    /// <param name="logger">Журнал ошибок транспорта без тела события.</param>
    public RabbitMqEventSubscription(IChannel consumerChannel, IChannel publisherChannel,
        CancellationTokenSource lifetime,
        MessageConsumer pipeline, RabbitMqEventTracing tracing, ILogger<RabbitMqEventSubscription> logger)
    {
        this.consumerChannel = consumerChannel;
        this.publisherChannel = publisherChannel;
        this.lifetime = lifetime;
        this.pipeline = pipeline;
        this.tracing = tracing;
        this.logger = logger;
    }

    /// <inheritdoc />
    public Task Completion => this.completion.Task;

    internal async Task StartAsync(string queue, Func<IncomingEvent, CancellationToken, Task> handler,
        IReadOnlyList<string> stages, CancellationToken ct)
    {
        this.consumerChannel.ChannelShutdownAsync += (_, _) =>
        {
            this.completion.TrySetResult();
            return Task.CompletedTask;
        };
        this.publisherChannel.ChannelShutdownAsync += (_, _) =>
        {
            this.completion.TrySetResult();
            return Task.CompletedTask;
        };
        this.consumerChannel.CallbackExceptionAsync += (_, _) =>
        {
            this.completion.TrySetResult();
            return Task.CompletedTask;
        };
        await this.consumerChannel.BasicQosAsync(0, 1, false, ct);
        var consumer = new AsyncEventingBasicConsumer(this.consumerChannel);
        consumer.UnregisteredAsync += (_, _) =>
        {
            this.completion.TrySetResult();
            return Task.CompletedTask;
        };
        consumer.ReceivedAsync += async (_, args) =>
        {
            var type = string.IsNullOrEmpty(args.BasicProperties.Type) ? args.RoutingKey : args.BasicProperties.Type;
            var delivery = new RabbitMqDelivery(this.consumerChannel, args, type);
            try
            {
                await this.pipeline.ProcessAsync(delivery, stages, async token =>
                {
                    var trace = this.tracing.Read(args.BasicProperties.Headers);
                    using var activity = this.tracing.Start(trace);
                    await handler(
                        new IncomingEvent(args.Body, args.BasicProperties.MessageId, type, args.RoutingKey, trace),
                        token);
                }, this.lifetime.Token);
            }
            catch (OperationCanceledException) when (this.lifetime.IsCancellationRequested)
            {
                // Закрытие канала вернёт незавершённую доставку брокеру.
            }
            catch (Exception exception)
            {
                this.logger.LogWarning("Сбой транспорта событий RabbitMQ: {ErrorType}", exception.GetType().Name);
                try
                {
                    if (this.consumerChannel.IsOpen)
                    {
                        await delivery.RequeueAsync(CancellationToken.None);
                    }
                }
                finally
                {
                    this.completion.TrySetResult();
                }
            }
        };
        this.consumerTag = await this.consumerChannel.BasicConsumeAsync(queue, autoAck: false, consumer, ct);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await this.lifetime.CancelAsync();
        try
        {
            if (this.consumerChannel.IsOpen && this.consumerTag is { } tag)
            {
                await this.consumerChannel.BasicCancelAsync(tag);
            }
        }
        finally
        {
            try
            {
                await this.consumerChannel.DisposeAsync();
            }
            finally
            {
                await this.publisherChannel.DisposeAsync();
                this.lifetime.Dispose();
                this.completion.TrySetResult();
            }
        }
    }
}
