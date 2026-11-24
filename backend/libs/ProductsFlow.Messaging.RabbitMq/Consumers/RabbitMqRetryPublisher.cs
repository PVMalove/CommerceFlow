using ProductsFlow.Kernel.Platform.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace ProductsFlow.Messaging.RabbitMq.Consumers;

internal sealed class RabbitMqRetryPublisher(IChannel channel) : IRetryPublisher
{
    /// <summary>
    /// Сохраняет тело и свойства доставки при публикации в очередь повтора.
    /// </summary>
    /// <param name="incoming">Исходная доставка RabbitMQ с телом и свойствами AMQP.</param>
    /// <param name="queueName">Имя очереди назначения.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — <c>true</c> после подтверждённой отправки; <c>false</c> при неподтверждённой или немаршрутизируемой публикации.</returns>
    /// <exception cref="ArgumentException">Переданная доставка не является доставкой RabbitMQ.</exception>
    public async Task<bool> PublishAsync(IIncomingDelivery incoming, string queueName,
        CancellationToken cancellationToken)
    {
        if (incoming is not RabbitMqDelivery delivery)
        {
            throw new ArgumentException("Expected RabbitMQ delivery", nameof(incoming));
        }

        var original = delivery.Properties;
        var properties = new BasicProperties(original)
        {
            Headers = original.Headers is null ? null : new Dictionary<string, object?>(original.Headers)
        };

        try
        {
            await channel.BasicPublishAsync("", queueName, mandatory: true, properties, delivery.Body,
                cancellationToken);
            return true;
        }
        catch (RabbitMQClientException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
