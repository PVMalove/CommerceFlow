using System.Collections;
using System.Text;
using ProductsFlow.Kernel.Platform.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace ProductsFlow.Messaging.RabbitMq.Consumers;

internal sealed class RabbitMqDelivery(IChannel channel, BasicDeliverEventArgs args, string? eventType = null)
    : IIncomingDelivery
{
    /// <summary>
    /// Исходное тело AMQP-доставки без перекодирования.
    /// </summary>
    public ReadOnlyMemory<byte> Body => args.Body;

    /// <summary>
    /// Исходные свойства AMQP; используются при повторной публикации.
    /// </summary>
    public IReadOnlyBasicProperties Properties
    {
        get;
    } = eventType is null
        ? args.BasicProperties
        : new BasicProperties(args.BasicProperties) { Type = eventType };

    /// <summary>
    /// Имена очередей из заголовка x-death для определения следующего этапа повтора.
    /// </summary>
    public IReadOnlyList<string?> DeathQueueNames
    {
        get
        {
            if (Properties.Headers is null || !Properties.Headers.TryGetValue("x-death", out var value) ||
                value is not IList deaths)
            {
                return [];
            }

            var queues = new List<string?>();
            foreach (var item in deaths)
            {
                if (item is IDictionary<string, object?> entry && entry.TryGetValue("queue", out var queue))
                {
                    queues.Add(queue switch
                    {
                        byte[] bytes => Encoding.UTF8.GetString(bytes), string name => name, _ => null
                    });
                }
            }

            return queues;
        }
    }

    /// <summary>
    /// Подтверждает доставку после успешной обработки или подтверждённой публикации повтора.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task AckAsync(CancellationToken cancellationToken) =>
        channel.BasicAckAsync(args.DeliveryTag, multiple: false, cancellationToken).AsTask();

    /// <summary>
    /// Отклоняет доставку без возврата в исходную очередь, позволяя брокеру применить dead-letter-маршрут.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task RejectWithoutRequeueAsync(CancellationToken cancellationToken) =>
        channel.BasicRejectAsync(args.DeliveryTag, requeue: false, cancellationToken).AsTask();

    /// <summary>
    /// Отклоняет доставку с возвратом в очередь для повторной обработки.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task RequeueAsync(CancellationToken cancellationToken) => channel
        .BasicNackAsync(args.DeliveryTag, multiple: false, requeue: true, cancellationToken).AsTask();
}
