using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Application.Reconciliation;
using ProductsFlow.Identity.Host.Api.Authentication;
using ProductsFlow.Identity.Host.Api.Http;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Identity.Host.Api.Endpoints.Reconciliation.GetKeycloakReconciliation;

/// <summary>Чтение статуса сверки Keycloak (<c>GET /api/v1/users/{userId}/keycloak-reconciliations/{reconciliationId}</c>).</summary>
internal sealed class GetKeycloakReconciliationEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/users/{userId:guid}/keycloak-reconciliations/{reconciliationId:guid}", static async (
                Guid userId,
                Guid reconciliationId,
                AuthenticatedIdentityActor actor,
                HttpContext context,
                [FromServices] IQueryHandler<GetKeycloakReconciliationQuery, KeycloakReconciliationView> handler,
                [FromServices] IdentityHttpResults results,
                CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var outcome = await handler.Handle(
                    new GetKeycloakReconciliationQuery(actor.ActorId, userId, reconciliationId),
                    cancellationToken);
                if (outcome.IsFailure)
                {
                    return results.FromDomainError(outcome.Error);
                }

                var rec = outcome.Value;
                return Results.Ok(new ApiResponse<KeycloakReconciliationResponse>(new KeycloakReconciliationResponse(
                    rec.Id,
                    rec.UserId,
                    rec.CompletedAt.HasValue ? "completed" : "pending",
                    rec.Outcome,
                    rec.KeycloakFailure,
                    rec.RequestedAt,
                    rec.CompletedAt)));
            })
            .RequireAuthorization(IdentityAuthSchemes.AdminScheme)
            .WithName("GetKeycloakReconciliation")
            .WithSummary("Возвращает долговечный статус и исход сверки пользователя с Keycloak")
            .WithTags(EndpointTags.Reconciliation)
            .Produces<ApiResponse<KeycloakReconciliationResponse>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound);
    }

    private sealed record KeycloakReconciliationResponse(
        Guid ReconciliationId,
        Guid UserId,
        string Status,
        string? Outcome,
        string? KeycloakFailure,
        DateTimeOffset RequestedAt,
        DateTimeOffset? CompletedAt);
}
