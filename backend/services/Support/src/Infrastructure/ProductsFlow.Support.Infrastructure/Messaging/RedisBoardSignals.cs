using System.Threading.Channels;
using ProductsFlow.Support.Application.Realtime;
using StackExchange.Redis;

namespace ProductsFlow.Support.Infrastructure.Messaging;

internal sealed class RedisBoardSignals : ISupportBoardSignals
{
    private readonly SupportRedis redis;

    public RedisBoardSignals(SupportRedis redis)
    {
        this.redis = redis;
    }

    public async Task<ISupportBoardSubscription?> SubscribeAsync()
    {
        try
        {
            return new Subscription(await this.redis.SubscribeToBoardAsync());
        }
        catch (RedisException)
        {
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

        public ValueTask<bool> ReadAsync(CancellationToken cancellationToken)
        {
            return this.channel.Reader.ReadAsync(cancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            await this.subscription.UnsubscribeAsync();
        }
    }
}
