using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Application.Deactivation;
using ProductsFlow.Identity.Host.Api.Authentication;
using ProductsFlow.Identity.Host.Api.Http;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Identity.Host.Api.Endpoints.Deactivation.GetDeactivationOperation;

/// <summary>Чтение статуса операции деактивации (<c>GET /api/v1/users/{userId}/deactivation-operations/{operationId}</c>).</summary>
internal sealed class GetDeactivationOperationEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/users/{userId:guid}/deactivation-operations/{operationId:guid}", static async (
                Guid userId,
                Guid operationId,
                AuthenticatedIdentityActor actor,
                HttpContext context,
                [FromServices] IQueryHandler<GetDeactivationOperationQuery, DeactivationOperationView> handler,
                [FromServices] IdentityHttpResults results,
                CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var outcome = await handler.Handle(
                    new GetDeactivationOperationQuery(actor.ActorId, userId, operationId),
                    cancellationToken);
                if (outcome.IsFailure)
                {
                    return results.FromDomainError(outcome.Error);
                }

                var operation = outcome.Value;
                return Results.Ok(new ApiResponse<DeactivationOperationResponse>(new DeactivationOperationResponse(
                    operation.Id,
                    operation.UserId,
                    operation.CompletedAt.HasValue ? "completed" : "pending",
                    operation.RequestedAt,
                    operation.CompletedAt,
                    operation.CatalogCommittedAt,
                    operation.KeycloakRevokedAt,
                    operation.KeycloakFailure)));
            })
            .RequireAuthorization(IdentityAuthSchemes.AdminScheme)
            .WithName("GetUserDeactivationOperation")
            .WithSummary("Возвращает долговечный статус административной операции деактивации")
            .WithTags(EndpointTags.Deactivation)
            .Produces<ApiResponse<DeactivationOperationResponse>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound);
    }

    private sealed record DeactivationOperationResponse(
        Guid OperationId,
        Guid UserId,
        string Status,
        DateTimeOffset RequestedAt,
        DateTimeOffset? CompletedAt,
        DateTimeOffset? CatalogCommittedAt,
        DateTimeOffset? KeycloakRevokedAt,
        string? KeycloakFailure);
}
