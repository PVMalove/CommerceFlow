using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ProductsFlow.Support.Host.Api.Endpoints.Health;

/// <summary>
/// Liveness-проба Kubernetes (<c>GET /health/live</c> и совместимый псевдоним <c>GET /healthz</c>).
/// </summary>
public sealed class GetLivenessEndpoint : IEndpoint
{
    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
        app.MapGet("/healthz", () => Results.Ok(new { status = "live" }));
    }
}

/// <summary>
/// Readiness-проба Kubernetes (<c>GET /health/ready</c>), запускающая все проверки с тегом <see cref="ReadyTag"/>.
/// </summary>
public sealed class GetReadinessEndpoint : IEndpoint
{
    /// <summary>
    /// Тег проверок готовности для <see cref="HealthCheckService"/>.
    /// </summary>
    public const string ReadyTag = "ready";

    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/health/ready", async (HealthCheckService healthChecks, CancellationToken cancellationToken) =>
        {
            var report = await healthChecks.CheckHealthAsync(
                registration => registration.Tags.Contains(ReadyTag),
                cancellationToken);

            var payload = new
            {
                status = report.Status.ToString().ToLowerInvariant(),
                checks = report.Entries.ToDictionary(
                    entry => entry.Key,
                    entry => entry.Value.Status.ToString().ToLowerInvariant())
            };

            return report.Status == HealthStatus.Healthy
                ? Results.Ok(payload)
                : Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable);
        });
    }
}
