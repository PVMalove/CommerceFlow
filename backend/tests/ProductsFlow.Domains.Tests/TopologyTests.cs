using ProductsFlow.Kernel.Platform;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: Topology.
/// </summary>
public class TopologyTests
{
    private sealed class Channel : ITopologyChannel
    {
        /// <summary>
        /// Очереди, объявленные тестовым каналом.
        /// </summary>
        public Dictionary<string, IReadOnlyDictionary<string, object?>> Queues
        {
            get;
        } = [];

        /// <summary>
        /// Связи очередей, объявленные тестовым каналом.
        /// </summary>
        public List<(string Queue, string Exchange, string Key)> Bindings
        {
            get;
        } = [];

        /// <summary>
        /// Обменники, объявленные тестовым каналом.
        /// </summary>
        public List<(string Name, ExchangeKind Kind)> Exchanges
        {
            get;
        } = [];

        /// <summary>
        /// Объявляет обменник указанного типа и режима сохранения.
        /// </summary>
        /// <param name="name">Имя ресурса брокера.</param>
        /// <param name="kind">Тип маршрутизации обменника.</param>
        /// <param name="durable">Сохранение объявления после перезапуска брокера.</param>
        /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
        /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
        public Task DeclareExchangeAsync(string name, ExchangeKind kind, bool durable,
            CancellationToken cancellationToken)
        {
            Assert.True(durable);
            Exchanges.Add((name, kind));
            return Task.CompletedTask;
        }

        /// <summary>
        /// Объявляет очередь с настройками хранения, задержек и маршрутизации.
        /// </summary>
        /// <param name="name">Имя ресурса брокера.</param>
        /// <param name="durable">Сохранение объявления после перезапуска брокера.</param>
        /// <param name="arguments">Аргументы очереди: TTL в миллисекундах и параметры маршрутизации; <c>null</c> означает отсутствие значения.</param>
        /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
        /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
        public Task DeclareQueueAsync(string name, bool durable, IReadOnlyDictionary<string, object?> arguments,
            CancellationToken cancellationToken)
        {
            Assert.True(durable);
            Queues[name] = arguments;
            return Task.CompletedTask;
        }

        /// <summary>
        /// Связывает очередь с обменником и ключом маршрутизации.
        /// </summary>
        /// <param name="queue">Имя очереди для объявления или привязки.</param>
        /// <param name="exchange">Имя обменника сообщений.</param>
        /// <param name="key">Ключ идемпотентности операции.</param>
        /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
        /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
        public Task BindQueueAsync(string queue, string exchange, string key, CancellationToken cancellationToken)
        {
            Bindings.Add((queue, exchange, key));
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Проверяет единственного владельца команды и маршруты повторов и dead-letter.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task CommandQueueHasOneOwnerAndRetryAndDlqRoutesAsync()
    {
        var channel = new Channel();
        var name = await Topology.DeclareCommandAsync(channel, "payment.capture.v1");
        Assert.Equal("commands.payment.capture.v1", name);
        Assert.Contains((name, Outbox.CommandsExchange, "payment.capture.v1"), channel.Bindings);
        Assert.Equal("quorum", channel.Queues[name]["x-queue-type"]);
        Assert.Equal(5000, channel.Queues[name + ".retry.5s"]["x-message-ttl"]);
        Assert.Equal(name, channel.Queues[name + ".retry.2m"]["x-dead-letter-routing-key"]);
        Assert.Contains((name + ".dlq", Outbox.DeadLetterExchange, name), channel.Bindings);
    }

    /// <summary>
    /// Проверяет подписки очереди событий и TTL этапов повторов.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task EventQueueUsesConfiguredBindingsAndRetryDurationsAsync()
    {
        var channel = new Channel();
        var name = await Topology.DeclareEventsAsync(channel, "catalog",
            routingKeys: ["user.deleted.v1", "user.created.v1"],
            retryStages: new Dictionary<string, int> { ["retry.fast"] = 100 });
        Assert.Equal("catalog.user-events", name);
        Assert.Contains((name, Outbox.EventsExchange, "user.deleted.v1"), channel.Bindings);
        Assert.Equal(100, channel.Queues[name + ".retry.fast"]["x-message-ttl"]);
        Assert.DoesNotContain(name + ".retry.5s", channel.Queues.Keys);
    }
}
