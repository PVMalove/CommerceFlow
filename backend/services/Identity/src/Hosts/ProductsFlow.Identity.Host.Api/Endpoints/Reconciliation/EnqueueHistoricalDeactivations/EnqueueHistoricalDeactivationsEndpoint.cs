using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Application.Reconciliation;
using ProductsFlow.Identity.Host.Api.Authentication;
using ProductsFlow.Identity.Host.Api.Http;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Identity.Host.Api.Endpoints.Reconciliation.EnqueueHistoricalDeactivations;

/// <summary>Пакетная постановка сверок исторических деактиваций (<c>POST /api/v1/keycloak/reconciliations/historical-deactivations</c>).</summary>
internal sealed class EnqueueHistoricalDeactivationsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/keycloak/reconciliations/historical-deactivations", static async (
                int? limit,
                AuthenticatedIdentityActor actor,
                HttpContext context,
                [FromServices] ICommandHandler<EnqueueHistoricalDeactivationsCommand, HistoricalReconciliationBatchView> handler,
                [FromServices] IdentityHttpResults results,
                CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var outcome = await handler.Handle(
                    new EnqueueHistoricalDeactivationsCommand(actor.ActorId, limit ?? 100),
                    cancellationToken);
                if (outcome.IsFailure)
                {
                    return results.FromDomainError(outcome.Error);
                }

                return Results.Accepted(value: new ApiResponse<HistoricalReconciliationBatchResponse>(
                    new HistoricalReconciliationBatchResponse(outcome.Value.EnqueuedCount, outcome.Value.ReconciliationIds)));
            })
            .RequireAuthorization(IdentityAuthSchemes.AdminScheme)
            .WithName("EnqueueHistoricalDeactivations")
            .WithSummary("Ставит в очередь пакетную сверку исторических деактиваций с Keycloak")
            .WithTags(EndpointTags.Reconciliation)
            .Produces<ApiResponse<HistoricalReconciliationBatchResponse>>(StatusCodes.Status202Accepted)
            .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden);
    }

    private sealed record HistoricalReconciliationBatchResponse(int EnqueuedCount, IReadOnlyList<Guid> ReconciliationIds);
}
