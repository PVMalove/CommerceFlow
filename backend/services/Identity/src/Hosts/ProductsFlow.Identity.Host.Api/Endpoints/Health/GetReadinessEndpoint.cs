using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ProductsFlow.Identity.Host.Api.Endpoints.Health;

/// <summary>Kubernetes Readiness Probe (<c>GET /health/ready</c>) с проверкой PostgreSQL Identity.</summary>
public sealed class GetReadinessEndpoint : IEndpoint
{
    /// <summary>Тег readiness-проверок ASP.NET Core HealthChecks.</summary>
    public const string ReadyTag = "ready";

    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/health/ready", static async (
                [FromServices] HealthCheckService healthChecks,
                CancellationToken cancellationToken) =>
            {
                var report = await healthChecks.CheckHealthAsync(
                    registration => registration.Tags.Contains(ReadyTag),
                    cancellationToken);
                return report.Status == HealthStatus.Healthy
                    ? Results.Ok(new { status = "ready" })
                    : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            })
            .AllowAnonymous()
            .WithName("GetIdentityReadiness")
            .WithSummary("Проверка готовности Identity API и доступности PostgreSQL")
            .WithTags(EndpointTags.Health)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status503ServiceUnavailable);
    }
}
