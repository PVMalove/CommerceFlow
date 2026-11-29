using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Identity.Application.Deactivation;
using ProductsFlow.Identity.Host.Api.Authentication;
using ProductsFlow.Identity.Host.Api.Http;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Observability.Hardening;

namespace ProductsFlow.Identity.Host.Api.Endpoints.Deactivation.RequestDeactivation;

/// <summary>Запуск двухфазной деактивации пользователя (<c>PATCH /api/v1/users/{userId}/deactivate</c>).</summary>
internal sealed class RequestDeactivationEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPatch("/api/v1/users/{userId:guid}/deactivate", static async (
                Guid userId,
                AuthenticatedIdentityActor actor,
                HttpContext context,
                [FromServices] ICommandHandler<RequestDeactivationCommand, Guid> handler,
                [FromServices] IdentityHttpResults results,
                CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var outcome = await handler.Handle(new RequestDeactivationCommand(userId, actor.ActorId), cancellationToken);
                if (outcome.IsFailure)
                {
                    return results.FromDomainError(outcome.Error);
                }

                var location = $"/api/v1/users/{userId:D}/deactivation-operations/{outcome.Value:D}";
                return Results.Accepted(location, new ApiResponse<DeactivationAcceptedResponse>(
                    new DeactivationAcceptedResponse(outcome.Value, userId, "pending")));
            })
            .RequireAuthorization(IdentityAuthSchemes.AdminScheme)
            .RequireRateLimiting(ProductsFlowRateLimitPolicies.StrictWrite)
            .WithName("RequestUserDeactivation")
            .WithSummary("Запускает двухфазную деактивацию пользователя (барьер Catalog + отзыв сессий Keycloak)")
            .WithTags(EndpointTags.Deactivation)
            .Produces<ApiResponse<DeactivationAcceptedResponse>>(StatusCodes.Status202Accepted)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status409Conflict);
    }

    private sealed record DeactivationAcceptedResponse(Guid OperationId, Guid UserId, string Status);
}
