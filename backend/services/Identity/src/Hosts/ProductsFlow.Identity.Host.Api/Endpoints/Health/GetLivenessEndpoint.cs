namespace ProductsFlow.Identity.Host.Api.Endpoints.Health;

/// <summary>Kubernetes Liveness Probe (<c>GET /health/live</c>) без внешних зависимостей.</summary>
internal sealed class GetLivenessEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/health/live", static () => Results.Ok(new { status = "live" }))
            .AllowAnonymous()
            .WithName("GetIdentityLiveness")
            .WithSummary("Проверка живости процесса Identity API без внешних зависимостей")
            .WithTags(EndpointTags.Health)
            .Produces(StatusCodes.Status200OK);
    }
}
