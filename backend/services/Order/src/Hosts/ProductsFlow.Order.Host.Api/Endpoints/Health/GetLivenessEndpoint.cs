namespace ProductsFlow.Order.Host.Api.Endpoints.Health;

/// <summary>
/// Kubernetes Liveness Probe (<c>GET /health/live</c>): без внешних зависимостей для защиты от Restart Storm.
/// </summary>
internal sealed class GetLivenessEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/health/live", static () => Results.Ok(new { status = "ok" }))
            .AllowAnonymous()
            .WithName("GetOrderLiveness")
            .WithSummary("Проверка живости процесса Order API без внешних зависимостей")
            .WithTags(EndpointTags.Health)
            .Produces(StatusCodes.Status200OK);
    }
}
