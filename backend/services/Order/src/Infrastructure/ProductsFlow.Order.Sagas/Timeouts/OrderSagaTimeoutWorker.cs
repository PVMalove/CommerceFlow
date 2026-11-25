using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ProductsFlow.Order.Sagas.Timeouts;

/// <summary>
/// Периодически доставляет просроченные таймеры из PostgreSQL, в том числе после перезапуска процесса.
/// </summary>
/// <param name="scopes">Фабрика DI-областей для фоновой обработки.</param>
/// <param name="options">Параметры контекста или выполнения процесса.</param>
/// <param name="logger">Журнал процесса; секреты и содержимое токенов в него не передаются.</param>
public sealed class OrderSagaTimeoutWorker(
    IServiceScopeFactory scopes,
    OrderSagaOptions options,
    ILogger<OrderSagaTimeoutWorker> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.TimeoutPollInterval);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<OrderSagaTimeoutDispatcher>()
                    .RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Failed to dispatch persisted order saga timeouts.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
