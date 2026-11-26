using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Identity.Application.Reactivation;
using ProductsFlow.Identity.Host.Api.Authentication;
using ProductsFlow.Identity.Host.Api.Http;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Identity.Host.Api.Endpoints.Reactivation.RequestReactivation;

/// <summary>Запуск согласованной реактивации пользователя (<c>PATCH /api/v1/users/{userId}/activate</c>).</summary>
internal sealed class RequestReactivationEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPatch("/api/v1/users/{userId:guid}/activate", static async (
                Guid userId,
                AuthenticatedIdentityActor actor,
                HttpContext context,
                [FromServices] ICommandHandler<RequestReactivationCommand, Guid> handler,
                [FromServices] IdentityHttpResults results,
                CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var outcome = await handler.Handle(new RequestReactivationCommand(userId, actor.ActorId), cancellationToken);
                if (outcome.IsFailure)
                {
                    return results.FromDomainError(outcome.Error);
                }

                var location = $"/api/v1/users/{userId:D}/reactivation-operations/{outcome.Value:D}";
                return Results.Accepted(location, new ApiResponse<ReactivationAcceptedResponse>(
                    new ReactivationAcceptedResponse(outcome.Value, userId, "pending")));
            })
            .RequireAuthorization(IdentityAuthSchemes.AdminScheme)
            .WithName("RequestUserReactivation")
            .WithSummary("Запускает согласованную реактивацию пользователя с подтверждением в Keycloak")
            .WithTags(EndpointTags.Reactivation)
            .Produces<ApiResponse<ReactivationAcceptedResponse>>(StatusCodes.Status202Accepted)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status409Conflict);
    }

    private sealed record ReactivationAcceptedResponse(Guid OperationId, Guid UserId, string Status);
}
