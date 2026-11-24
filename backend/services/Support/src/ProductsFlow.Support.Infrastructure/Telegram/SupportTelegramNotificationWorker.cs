using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace ProductsFlow.Support.Infrastructure.Telegram;

internal sealed class SupportTelegramNotificationWorker : BackgroundService
{
    private readonly IServiceScopeFactory scopes;
    private readonly SupportTelegramClient telegram;
    private readonly ILogger<SupportTelegramNotificationWorker> logger;

    public SupportTelegramNotificationWorker(IServiceScopeFactory scopes, SupportTelegramClient telegram,
        ILogger<SupportTelegramNotificationWorker> logger)
    {
        this.scopes = scopes;
        this.telegram = telegram;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!this.telegram.IsEnabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = this.scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<SupportTelegramNotifications>()
                    .DispatchAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                this.logger.LogWarning("Будут повторены уведомления Telegram ({FailureType}).",
                    exception.GetType().Name);
            }
        }
    }
}
