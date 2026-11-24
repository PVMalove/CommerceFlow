using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ProductsFlow.Kernel.Platform.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace ProductsFlow.Messaging.RabbitMq.Consumers;

/// <summary>
/// Потребитель команд RabbitMQ с дедупликацией, повторами и контролем ошибок транспорта.
/// </summary>
public sealed class RabbitMqCommandConsumer : IAsyncDisposable
{
    private static readonly ActivitySource ActivitySource = new("ProductsFlow.Messaging.RabbitMq");
    private readonly IChannel consumerChannel;
    private readonly IChannel publisherChannel;
    private readonly CancellationTokenSource lifetime;
    private string? consumerTag;

    private RabbitMqCommandConsumer(IChannel consumerChannel, IChannel publisherChannel,
        CancellationTokenSource lifetime)
    {
        this.consumerChannel = consumerChannel;
        this.publisherChannel = publisherChannel;
        this.lifetime = lifetime;
    }

    /// <summary>
    /// Запускает потребление команд с транзакционной дедупликацией и обработкой повторов.
    /// </summary>
    /// <param name="connection">Открытое подключение; вызывающая сторона управляет его временем жизни.</param>
    /// <param name="queueName">Имя очереди назначения.</param>
    /// <param name="processor">Транзакционная дедупликация и выполнение команды.</param>
    /// <param name="handler">Обработчик бизнес-операции; исключение отменяет успешную обработку сообщения.</param>
    /// <param name="retryStages">Имена этапов и задержки в миллисекундах; <c>null</c> выбирает стандартные задержки.</param>
    /// <param name="onTransportError">Обработчик ошибок транспорта; <c>null</c> отключает дополнительное уведомление.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — запущенный потребитель; его освобождение прекращает приём и закрывает канал.</returns>
    public static async Task<RabbitMqCommandConsumer> StartAsync(
        IConnection connection,
        string queueName,
        CommandProcessor processor,
        Func<ICommandTransaction, CommandEnvelope, CancellationToken, Task> handler,
        IReadOnlyList<string>? retryStages = null,
        Action<Exception>? onTransportError = null,
        CancellationToken cancellationToken = default)
    {
        // The token governs startup; disposing the consumer governs its lifetime.
        var lifetime = new CancellationTokenSource();
        IChannel? consumerChannel = null;
        IChannel? publisherChannel = null;
        try
        {
            consumerChannel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);
            publisherChannel = await connection.CreateChannelAsync(
                new CreateChannelOptions(publisherConfirmationsEnabled: true,
                    publisherConfirmationTrackingEnabled: true), cancellationToken);
            await consumerChannel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken);
            var result = new RabbitMqCommandConsumer(consumerChannel, publisherChannel, lifetime);
            var consumer = new AsyncEventingBasicConsumer(consumerChannel);
            var pipeline = new MessageConsumer(new RabbitMqRetryPublisher(publisherChannel));
            var stageQueues = (retryStages ?? ConsumerRetry.Stages).Select(stage => $"{queueName}.{stage}").ToArray();
            consumer.ReceivedAsync += async (_, args) =>
            {
                var delivery = new RabbitMqDelivery(consumerChannel, args);
                try
                {
                    await pipeline.ProcessAsync(delivery, stageQueues, async ct =>
                    {
                        var trace = ReadTraceContext(delivery.Properties.Headers);
                        using var activity = StartActivity(trace);
                        var command = CommandEnvelope.Parse(delivery.Body.Span, delivery.Properties.MessageId,
                            delivery.Properties.Type);
                        await processor.ProcessAsync(command, trace.Count > 0 ? JsonSerializer.Serialize(trace) : null,
                            handler, ct);
                    }, lifetime.Token);
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
                {
                    // Closing the channel requeues the unacknowledged delivery.
                }
                catch (Exception ex)
                {
                    try
                    {
                        onTransportError?.Invoke(ex);
                    }
                    finally
                    {
                        if (consumerChannel.IsOpen)
                        {
                            await delivery.RequeueAsync(CancellationToken.None);
                        }
                    }
                }
            };
            result.consumerTag =
                await consumerChannel.BasicConsumeAsync(queueName, autoAck: false, consumer, cancellationToken);
            return result;
        }
        catch
        {
            if (publisherChannel is not null) await publisherChannel.DisposeAsync();
            if (consumerChannel is not null) await consumerChannel.DisposeAsync();
            lifetime.Dispose();
            throw;
        }
    }

    private static Dictionary<string, string> ReadTraceContext(IDictionary<string, object?>? headers)
    {
        var carrier = new Dictionary<string, string>();
        if (headers is null) return carrier;
        foreach (var key in new[] { "traceparent", "tracestate" })
        {
            if (!headers.TryGetValue(key, out var raw)) continue;
            var value = raw switch { byte[] bytes => Encoding.UTF8.GetString(bytes), string text => text, _ => null };
            if (value is not null) carrier[key] = value;
        }

        return carrier;
    }

    private static Activity? StartActivity(IReadOnlyDictionary<string, string> trace)
    {
        trace.TryGetValue("traceparent", out var traceparent);
        trace.TryGetValue("tracestate", out var tracestate);
        return ActivityContext.TryParse(traceparent, tracestate, isRemote: true, out var parent)
            ? ActivitySource.StartActivity("consume_message", ActivityKind.Consumer, parent)
            : ActivitySource.StartActivity("consume_message", ActivityKind.Consumer);
    }

    /// <summary>
    /// Освобождает принадлежащие экземпляру ресурсы.
    /// </summary>
    /// <returns>Задача <see cref="ValueTask"/>, которая завершается после выполнения операции.</returns>
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        try
        {
            if (consumerChannel.IsOpen && consumerTag is not null) await consumerChannel.BasicCancelAsync(consumerTag);
        }
        finally
        {
            await consumerChannel.DisposeAsync();
            await publisherChannel.DisposeAsync();
            lifetime.Dispose();
        }
    }
}
