using Microsoft.Extensions.Diagnostics.HealthChecks;
using ProductsFlow.Order.Persistence.Postgres;

namespace ProductsFlow.Order.Host.Api.Health;

/// <summary>
/// Проверка готовности базы данных PostgreSQL микросервиса Order для <c>/health/ready</c> (не вызывается в <c>/health/live</c>).
/// </summary>
/// <param name="probe">Лёгкая проба подключения к PostgreSQL.</param>
public sealed class OrderPostgresReadinessHealthCheck(IOrderPostgresReadinessProbe probe) : IHealthCheck
{
    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));

        try
        {
            var ready = await probe.IsReadyAsync(timeout.Token);
            return ready
                ? HealthCheckResult.Healthy("PostgreSQL Order database is reachable.")
                : HealthCheckResult.Unhealthy("PostgreSQL Order database refused connection.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("PostgreSQL Order database check failed.", exception);
        }
    }
}
