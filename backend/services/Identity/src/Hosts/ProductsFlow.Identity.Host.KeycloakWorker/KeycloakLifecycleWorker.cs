using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Identity.Infrastructure.Deactivation;
using ProductsFlow.Identity.Infrastructure.Reactivation;
using ProductsFlow.Identity.Infrastructure.Reconciliation;

namespace ProductsFlow.Identity.Host.KeycloakWorker;

/// <summary>
/// Фоновый воркер административных операций Keycloak (приоритет: отзыв → реактивация → сверка).
/// Полностью изолирован от RabbitMQ и ASP.NET Core.
/// </summary>
public sealed partial class KeycloakLifecycleWorker(
    KeycloakRevocationJobs revocations,
    KeycloakReactivationJobs reactivations,
    KeycloakReconciliationJobs reconciliations,
    IOptionsMonitor<KeycloakLifecycleWorkerOptions> options,
    TimeProvider clock,
    ILogger<KeycloakLifecycleWorker> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var settings = options.CurrentValue;
            var delay = TimeSpan.FromMilliseconds(settings.IdlePollIntervalMilliseconds);
            try
            {
                // Prioritize security revocations ahead of reactivations and background reconciliations.
                if (await revocations.RunOnceAsync(stoppingToken)
                    || await reactivations.RunOnceAsync(stoppingToken)
                    || await reconciliations.RunOnceAsync(stoppingToken))
                {
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogFailure(logger, exception.GetType().Name);
                delay = TimeSpan.FromMilliseconds(settings.ErrorRetryDelayMilliseconds);
            }

            await Task.Delay(delay, clock, stoppingToken);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Keycloak lifecycle worker failed ({ErrorType})")]
    private static partial void LogFailure(ILogger logger, string errorType);
}
