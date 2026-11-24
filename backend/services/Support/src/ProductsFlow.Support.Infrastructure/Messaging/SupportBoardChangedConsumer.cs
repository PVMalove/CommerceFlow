using ProductsFlow.Support.Api.Messaging;
using MassTransit;

namespace ProductsFlow.Support.Infrastructure.Messaging;

internal sealed class SupportBoardChangedConsumer : IConsumer<SupportBoardChanged>
{
    private readonly SupportRedis redis;

    public SupportBoardChangedConsumer(SupportRedis redis)
    {
        this.redis = redis;
    }

    public Task Consume(ConsumeContext<SupportBoardChanged> context)
    {
        return this.redis.PublishBoardChangedAsync();
    }
}
