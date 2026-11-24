namespace ProductsFlow.Catalog.Api.Endpoints.Health;

/// <summary>
/// Kubernetes Liveness Probe (<c>GET /health/live</c>): без внешних зависимостей для защиты от Restart Storm.
/// </summary>
internal sealed class GetLivenessEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/health/live", static () => Results.Ok(new { status = "ok" }))
            .AllowAnonymous()
            .WithName("GetCatalogLiveness")
            .WithSummary("Проверка живости процесса Catalog API без внешних зависимостей")
            .WithTags(EndpointTags.Health)
            .Produces(StatusCodes.Status200OK);
    }
}
