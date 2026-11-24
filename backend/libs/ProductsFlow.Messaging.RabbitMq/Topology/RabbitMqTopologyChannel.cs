using ProductsFlow.Kernel.Platform.Messaging;
using RabbitMQ.Client;

namespace ProductsFlow.Messaging.RabbitMq.Topology;

// Own the IChannel in the caller: RabbitMQ channels must not be used concurrently.
/// <summary>
/// Адаптер объявления топологии через канал RabbitMQ.
/// </summary>
/// <param name="channel">Канал объявления топологии брокера.</param>
public sealed class RabbitMqTopologyChannel(IChannel channel) : ITopologyChannel
{
    /// <summary>
    /// Объявляет обменник указанного типа и режима сохранения.
    /// </summary>
    /// <param name="name">Имя ресурса брокера.</param>
    /// <param name="kind">Тип маршрутизации обменника.</param>
    /// <param name="durable">Сохранение объявления после перезапуска брокера.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task
        DeclareExchangeAsync(string name, ExchangeKind kind, bool durable, CancellationToken cancellationToken) =>
        channel.ExchangeDeclareAsync(name, kind == ExchangeKind.Topic ? ExchangeType.Topic : ExchangeType.Direct,
            durable: durable, autoDelete: false, cancellationToken: cancellationToken);

    /// <summary>
    /// Объявляет очередь с настройками хранения, задержек и маршрутизации.
    /// </summary>
    /// <param name="name">Имя ресурса брокера.</param>
    /// <param name="durable">Сохранение объявления после перезапуска брокера.</param>
    /// <param name="arguments">Аргументы очереди: TTL в миллисекундах и параметры маршрутизации; <c>null</c> означает отсутствие значения.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public async Task DeclareQueueAsync(string name, bool durable, IReadOnlyDictionary<string, object?> arguments,
        CancellationToken cancellationToken) => _ = await channel.QueueDeclareAsync(name, durable: durable,
        exclusive: false, autoDelete: false, arguments: arguments.ToDictionary(pair => pair.Key, pair => pair.Value),
        cancellationToken: cancellationToken);

    /// <summary>
    /// Связывает очередь с обменником и ключом маршрутизации.
    /// </summary>
    /// <param name="queue">Имя очереди для объявления или привязки.</param>
    /// <param name="exchange">Имя обменника сообщений.</param>
    /// <param name="routingKey">Ключ маршрутизации сообщения.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task BindQueueAsync(string queue, string exchange, string routingKey, CancellationToken cancellationToken) =>
        channel.QueueBindAsync(queue, exchange, routingKey, cancellationToken: cancellationToken);
}
