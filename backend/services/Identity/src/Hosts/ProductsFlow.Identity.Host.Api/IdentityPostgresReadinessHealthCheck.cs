using Microsoft.Extensions.Diagnostics.HealthChecks;
using ProductsFlow.Identity.Persistence.Postgres;

namespace ProductsFlow.Identity.Host.Api;

/// <summary>Проверка готовности PostgreSQL Identity для <c>/health/ready</c>.</summary>
/// <param name="probe">Сетевой зонд PostgreSQL Identity.</param>
public sealed class IdentityPostgresReadinessHealthCheck(IdentityPostgresReadinessProbe probe) : IHealthCheck
{
    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await probe.CheckAsync(cancellationToken)
                ? HealthCheckResult.Healthy("Identity PostgreSQL is reachable.")
                : HealthCheckResult.Unhealthy("Identity PostgreSQL probe returned false.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("Identity PostgreSQL is unavailable.", exception);
        }
    }
}
