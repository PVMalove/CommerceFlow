using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ProductsFlow.Order.Host.Api.Endpoints.Health;

/// <summary>
/// Kubernetes Readiness Probe (<c>GET /health/ready</c>): проверяет только тегированные <c>"ready"</c>-зависимости БД.
/// </summary>
public sealed class GetReadinessEndpoint : IEndpoint
{
    /// <summary>
    /// Тег проверок готовности для <c>/health/ready</c>.
    /// </summary>
    public const string ReadyTag = "ready";

    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/health/ready", static async (
                [FromServices] HealthCheckService? healthChecks,
                CancellationToken cancellationToken) =>
            {
                if (healthChecks is null)
                {
                    return Results.Ok(new { status = "ready" });
                }

                var report = await healthChecks.CheckHealthAsync(
                    static registration => registration.Tags.Contains(ReadyTag),
                    cancellationToken);

                var checks = new Dictionary<string, string>(report.Entries.Count, StringComparer.Ordinal);
                foreach (var entry in report.Entries)
                {
                    checks[entry.Key] = entry.Value.Status.ToString().ToLowerInvariant();
                }

                var payload = new
                {
                    status = report.Status == HealthStatus.Healthy ? "ready" : "unhealthy",
                    checks
                };

                return report.Status == HealthStatus.Healthy
                    ? Results.Ok(payload)
                    : Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable);
            })
            .AllowAnonymous()
            .WithName("GetOrderReadiness")
            .WithSummary("Проверка готовности критичной БД PostgreSQL сервиса Order")
            .WithTags(EndpointTags.Health)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status503ServiceUnavailable);
    }
}
