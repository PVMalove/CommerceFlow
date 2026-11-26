using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Identity.Application.Reconciliation;
using ProductsFlow.Identity.Host.Api.Authentication;
using ProductsFlow.Identity.Host.Api.Http;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Identity.Host.Api.Endpoints.Reconciliation.RequestKeycloakReconciliation;

/// <summary>Запуск одиночной сверки Keycloak (<c>POST /api/v1/users/{userId}/keycloak-reconciliations</c>).</summary>
internal sealed class RequestKeycloakReconciliationEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/users/{userId:guid}/keycloak-reconciliations", static async (
                Guid userId,
                AuthenticatedIdentityActor actor,
                HttpContext context,
                [FromServices] ICommandHandler<RequestKeycloakReconciliationCommand, Guid> handler,
                [FromServices] IdentityHttpResults results,
                CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var outcome = await handler.Handle(
                    new RequestKeycloakReconciliationCommand(userId, actor.ActorId),
                    cancellationToken);
                if (outcome.IsFailure)
                {
                    return results.FromDomainError(outcome.Error);
                }

                var location = $"/api/v1/users/{userId:D}/keycloak-reconciliations/{outcome.Value:D}";
                return Results.Accepted(location, new ApiResponse<ReconciliationAcceptedResponse>(
                    new ReconciliationAcceptedResponse(outcome.Value, userId, "pending")));
            })
            .RequireAuthorization(IdentityAuthSchemes.AdminScheme)
            .WithName("RequestKeycloakReconciliation")
            .WithSummary("Запускает административную сверку привязки и статуса пользователя в Keycloak")
            .WithTags(EndpointTags.Reconciliation)
            .Produces<ApiResponse<ReconciliationAcceptedResponse>>(StatusCodes.Status202Accepted)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status409Conflict);
    }

    private sealed record ReconciliationAcceptedResponse(Guid ReconciliationId, Guid UserId, string Status);
}
