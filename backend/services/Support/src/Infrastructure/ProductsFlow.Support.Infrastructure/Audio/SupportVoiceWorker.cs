using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Support.Infrastructure.Messaging;
using StackExchange.Redis;

namespace ProductsFlow.Support.Infrastructure.Audio;

internal sealed class SupportVoiceWorker : BackgroundService
{
    private readonly IServiceScopeFactory scopes;
    private readonly SupportRedis redis;
    private readonly TimeProvider clock;
    private readonly ILogger<SupportVoiceWorker> logger;

    public SupportVoiceWorker(IServiceScopeFactory scopes, SupportRedis redis, TimeProvider clock,
        ILogger<SupportVoiceWorker> logger)
    {
        this.scopes = scopes;
        this.redis = redis;
        this.clock = clock;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        var nextScan = DateTimeOffset.MinValue;
        do
        {
            try
            {
                var signalled = await ReadSignalsAsync();
                IReadOnlyList<Guid> due = [];
                var now = this.clock.GetUtcNow();
                if (now >= nextScan)
                {
                    await using var scan = this.scopes.CreateAsyncScope();
                    due = await scan.ServiceProvider.GetRequiredService<TranscribeSupportVoice>()
                        .ReadDueAsync(stoppingToken);
                    nextScan = now.AddSeconds(10);
                }

                foreach (var id in signalled.Concat(due).Distinct())
                {
                    await using var job = this.scopes.CreateAsyncScope();
                    await job.ServiceProvider.GetRequiredService<TranscribeSupportVoice>().RunAsync(id, stoppingToken);
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                this.logger.LogWarning("Будет повторена обработка голосовых обращений ({FailureType}).",
                    exception.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task<IReadOnlyList<Guid>> ReadSignalsAsync()
    {
        try
        {
            return await this.redis.ReadVoiceAsync();
        }
        catch (RedisException)
        {
            return [];
        }
    }
}
