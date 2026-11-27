using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Support.Application.Realtime;
using StackExchange.Redis;

namespace ProductsFlow.Support.Realtime.Redis;

/// <summary>
/// Сетевой зонд готовности Redis Support (<c>PING</c>) для <c>/health/ready</c>.
/// </summary>
public interface ISupportRedisReadinessProbe
{
    /// <summary>
    /// Выполняет команду <c>PING</c> в Redis.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns><c>true</c>, если Redis отвечает; иначе <c>false</c>.</returns>
    Task<bool> CheckAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Порт Redis Streams (очередь расшифровки голоса) и Pub/Sub (сигналы обновления доски Support).
/// </summary>
public interface ISupportRedisTransport
{
    /// <summary>
    /// Отправляет идентификатор голосовой заявки в Redis Stream.
    /// </summary>
    /// <param name="intakeId">Идентификатор заявки.</param>
    Task SignalVoiceAsync(Guid intakeId);

    /// <summary>
    /// Читает пакет идентификаторов голосовых заявок из Consumer Group Redis Stream.
    /// </summary>
    /// <returns>Список валидных идентификаторов заявок.</returns>
    Task<IReadOnlyList<Guid>> ReadVoiceAsync();

    /// <summary>
    /// Публикует сигнал об изменении доски в Redis Pub/Sub.
    /// </summary>
    Task PublishBoardChangedAsync();

    /// <summary>
    /// Подписывается на Pub/Sub-канал изменений доски.
    /// </summary>
    /// <returns>Очередь сообщений канала Redis.</returns>
    Task<ChannelMessageQueue> SubscribeToBoardAsync();
}

/// <summary>
/// Реализация <see cref="ISupportRedisTransport"/> и <see cref="ISupportRedisReadinessProbe"/> поверх <c>StackExchange.Redis</c>.
/// </summary>
/// <param name="options">Параметры Redis Support.</param>
/// <param name="logger">Структурированный журнал адаптера Redis.</param>
public sealed class StackExchangeSupportRedisTransport(
    IOptions<SupportRedisOptions> options,
    ILogger<StackExchangeSupportRedisTransport> logger) : ISupportRedisTransport, ISupportRedisReadinessProbe, IDisposable
{
    private const string VoiceGroup = "support-transcribers";
    private readonly string consumerName = Guid.NewGuid().ToString("N");
    private readonly Lazy<IConnectionMultiplexer> connection = new(() =>
    {
        var config = ConfigurationOptions.Parse(options.Value.ConnectionString);
        config.AbortOnConnectFail = false;
        return ConnectionMultiplexer.Connect(config);
    });

    /// <inheritdoc />
    public async Task<bool> CheckAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var latency = await this.connection.Value.GetDatabase().PingAsync();
        return latency >= TimeSpan.Zero;
    }

    /// <inheritdoc />
    public Task SignalVoiceAsync(Guid intakeId) =>
        this.connection.Value.GetDatabase().StreamAddAsync(
            options.Value.VoiceStreamKey,
            "id",
            intakeId.ToString("N"),
            maxLength: 4096,
            useApproximateMaxLength: true);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> ReadVoiceAsync()
    {
        var streamKey = options.Value.VoiceStreamKey;
        var database = this.connection.Value.GetDatabase();
        StreamEntry[] entries;
        try
        {
            entries = await database.StreamReadGroupAsync(streamKey, VoiceGroup, this.consumerName, ">", count: 8, noAck: true);
        }
        catch (RedisServerException exception) when (exception.Message.StartsWith("NOGROUP", StringComparison.Ordinal))
        {
            try
            {
                await database.StreamCreateConsumerGroupAsync(streamKey, VoiceGroup, "0-0", createStream: true);
                SupportRedisLog.ConsumerGroupCreated(logger, streamKey, VoiceGroup);
            }
            catch (RedisServerException concurrent) when (concurrent.Message.StartsWith("BUSYGROUP", StringComparison.Ordinal))
            {
                // Группа уже создана параллельным воркером.
            }

            return [];
        }

        return entries
            .Select(entry => Guid.TryParse(entry["id"].ToString(), out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .ToArray();
    }

    /// <inheritdoc />
    public Task PublishBoardChangedAsync() =>
        this.connection.Value.GetSubscriber().PublishAsync(RedisChannel.Literal(options.Value.BoardChannel), "changed");

    /// <inheritdoc />
    public Task<ChannelMessageQueue> SubscribeToBoardAsync() =>
        this.connection.Value.GetSubscriber().SubscribeAsync(RedisChannel.Literal(options.Value.BoardChannel));

    /// <inheritdoc />
    public void Dispose()
    {
        if (this.connection.IsValueCreated)
        {
            this.connection.Value.Dispose();
        }
    }
}

/// <summary>
/// Реализация <see cref="ISupportBoardSignals"/> с ограниченным 1-элементным каналом (<c>DropWrite</c>)
/// для защиты от утечек памяти при медленных WebSocket-клиентах.
/// </summary>
/// <param name="transport">Транспорт Redis Support.</param>
/// <param name="logger">Структурированный журнал.</param>
public sealed class RedisSupportBoardSignals(
    ISupportRedisTransport transport,
    ILogger<RedisSupportBoardSignals> logger) : ISupportBoardSignals
{
    /// <inheritdoc />
    public async Task<ISupportBoardSubscription?> SubscribeAsync()
    {
        try
        {
            return new Subscription(await transport.SubscribeToBoardAsync());
        }
        catch (RedisException exception)
        {
            SupportRedisLog.SubscribeFailed(logger, exception);
            return null;
        }
    }

    private sealed class Subscription : ISupportBoardSubscription
    {
        private readonly ChannelMessageQueue subscription;
        private readonly Channel<bool> channel = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true
        });

        public Subscription(ChannelMessageQueue subscription)
        {
            this.subscription = subscription;
            subscription.OnMessage(_ => this.channel.Writer.TryWrite(true));
        }

        public ValueTask<bool> ReadAsync(CancellationToken cancellationToken) =>
            this.channel.Reader.ReadAsync(cancellationToken);

        public async ValueTask DisposeAsync() =>
            await this.subscription.UnsubscribeAsync();
    }
}

/// <summary>
/// Структурированные журналы адаптера Redis Support через <c>[LoggerMessage]</c>.
/// </summary>
internal static partial class SupportRedisLog
{
    [LoggerMessage(EventId = 7311, Level = LogLevel.Information, Message = "Created Redis Stream consumer group {Group} on stream {StreamKey}")]
    internal static partial void ConsumerGroupCreated(ILogger logger, string streamKey, string group);

    [LoggerMessage(EventId = 7312, Level = LogLevel.Warning, Message = "Failed to subscribe to Support Redis board channel")]
    internal static partial void SubscribeFailed(ILogger logger, Exception exception);
}
