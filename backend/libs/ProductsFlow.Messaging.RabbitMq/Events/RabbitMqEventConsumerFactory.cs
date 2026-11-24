using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Messaging.RabbitMq.Consumers;
using ProductsFlow.Messaging.RabbitMq.Topology;
using RabbitMQ.Client;

namespace ProductsFlow.Messaging.RabbitMq.Events;

/// <summary>
/// Создаёт DI-подписки с отдельными каналами доставки и подтверждаемой публикации повторов.
/// </summary>
/// <param name="services">Корневой контейнер сервисов транспорта.</param>
public sealed class RabbitMqEventConsumerFactory(IServiceProvider services)
{
    /// <summary>
    /// Объявляет durable topology событий через DI-адаптер на отдельном временном канале.
    /// </summary>
    /// <param name="connection">Подключение вызывающей стороны.</param>
    /// <param name="serviceName">Имя сервиса-владельца очереди.</param>
    /// <param name="queueName">Имя основной очереди.</param>
    /// <param name="routingKeys">Подписки на типы событий.</param>
    /// <param name="retryStages">Упорядоченные суффиксы очередей повторов и TTL в миллисекундах.</param>
    /// <param name="cancellationToken">Токен отмены объявления.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит имя очереди.</returns>
    public async Task<string> DeclareAsync(IConnection connection, string serviceName, string queueName,
        IEnumerable<string> routingKeys, IReadOnlyDictionary<string, int> retryStages,
        CancellationToken cancellationToken = default)
    {
        await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);
        var topology = ActivatorUtilities.CreateInstance<RabbitMqTopologyChannel>(services, channel);
        return await Kernel.Platform.Messaging.Topology.DeclareEventsAsync(topology, serviceName, queueName,
            routingKeys, retryStages, cancellationToken);
    }

    /// <summary>
    /// Начинает последовательную обработку очереди; освобождение возвращает незавершённые доставки брокеру.
    /// </summary>
    /// <param name="connection">Подключение, принадлежащее вызывающему.</param>
    /// <param name="queue">Предварительно объявленная очередь событий.</param>
    /// <param name="handler">Обработчик, завершающий транзакцию до возврата.</param>
    /// <param name="retryStages">Полные имена объявленных очередей повторов.</param>
    /// <param name="cancellationToken">Токен отмены запуска; дальнейшим временем жизни управляет подписка.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит активную подписку.</returns>
    public async Task<IRabbitMqEventSubscription> StartAsync(IConnection connection, string queue,
        Func<IncomingEvent, CancellationToken, Task> handler, IReadOnlyList<string> retryStages,
        CancellationToken cancellationToken = default)
    {
        IChannel? incoming = null;
        IChannel? outgoing = null;
        var lifetime = new CancellationTokenSource();
        RabbitMqEventSubscription? subscription = null;
        try
        {
            incoming = await connection.CreateChannelAsync(cancellationToken: cancellationToken);
            outgoing = await connection.CreateChannelAsync(new CreateChannelOptions(publisherConfirmationsEnabled: true,
                publisherConfirmationTrackingEnabled: true), cancellationToken);
            var retries = ActivatorUtilities.CreateInstance<RabbitMqRetryPublisher>(services, outgoing);
            var pipeline = ActivatorUtilities.CreateInstance<MessageConsumer>(services, retries);
            subscription =
                ActivatorUtilities.CreateInstance<RabbitMqEventSubscription>(services, incoming, outgoing, lifetime,
                    pipeline);
            await subscription.StartAsync(queue, handler, retryStages, cancellationToken);
            return subscription;
        }
        catch
        {
            if (subscription is not null)
            {
                await subscription.DisposeAsync();
            }
            else
            {
                if (outgoing is not null)
                {
                    await outgoing.DisposeAsync();
                }

                if (incoming is not null)
                {
                    await incoming.DisposeAsync();
                }

                lifetime.Dispose();
            }

            throw;
        }
    }
}
