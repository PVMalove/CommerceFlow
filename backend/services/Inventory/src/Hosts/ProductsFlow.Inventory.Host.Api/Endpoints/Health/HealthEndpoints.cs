using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace ProductsFlow.Inventory.Host.Api.Endpoints.Health;

/// <summary>
/// Liveness-зонд <c>GET /health/live</c> без проверки внешних зависимостей (Kubernetes livenessProbe).
/// </summary>
public sealed class GetLivenessEndpoint : IEndpoint
{
    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app) =>
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
}

/// <summary>
/// Readiness-зонд <c>GET /health/ready</c> с тегированными проверками <see cref="ReadyTag"/> (Kubernetes readinessProbe).
/// </summary>
public sealed class GetReadinessEndpoint : IEndpoint
{
    /// <summary>
    /// Тег проверок, включаемых в <c>/health/ready</c>.
    /// </summary>
    public const string ReadyTag = "ready";

    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app) =>
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains(ReadyTag)
        });
}
