using StackExchange.Redis;

namespace ProductsFlow.Support.Infrastructure.Messaging;

internal sealed class SupportRedis
{
    private const string VoiceStream = "productsflow:support:voice";
    private const string VoiceGroup = "support-transcribers";
    private static readonly RedisChannel BoardChannel = RedisChannel.Literal("productsflow:support:board");
    private readonly IConnectionMultiplexer connection;
    private readonly string consumerName = Guid.NewGuid().ToString("N");

    public SupportRedis(IConnectionMultiplexer connection)
    {
        this.connection = connection;
    }

    public Task SignalVoiceAsync(Guid intakeId)
    {
        return this.connection.GetDatabase().StreamAddAsync(VoiceStream, "id", intakeId.ToString("N"),
            maxLength: 4096, useApproximateMaxLength: true);
    }

    public async Task<IReadOnlyList<Guid>> ReadVoiceAsync()
    {
        var database = this.connection.GetDatabase();
        StreamEntry[] entries;
        try
        {
            entries = await database.StreamReadGroupAsync(VoiceStream, VoiceGroup, this.consumerName, ">",
                count: 8, noAck: true);
        }
        catch (RedisServerException exception) when (exception.Message.StartsWith("NOGROUP", StringComparison.Ordinal))
        {
            try
            {
                await database.StreamCreateConsumerGroupAsync(VoiceStream, VoiceGroup, "0-0", createStream: true);
            }
            catch (RedisServerException concurrent) when (concurrent.Message.StartsWith("BUSYGROUP",
                                                              StringComparison.Ordinal))
            {
                // Другой воркер уже создал группу.
            }

            return [];
        }

        return entries.Select(entry => Guid.TryParse(entry["id"].ToString(), out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty).ToArray();
    }

    public Task PublishBoardChangedAsync()
    {
        return this.connection.GetSubscriber().PublishAsync(BoardChannel, "changed");
    }

    public Task<ChannelMessageQueue> SubscribeToBoardAsync()
    {
        return this.connection.GetSubscriber().SubscribeAsync(BoardChannel);
    }
}
