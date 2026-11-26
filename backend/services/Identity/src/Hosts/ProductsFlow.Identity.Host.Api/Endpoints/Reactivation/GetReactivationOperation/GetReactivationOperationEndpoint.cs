using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Application.Reactivation;
using ProductsFlow.Identity.Host.Api.Authentication;
using ProductsFlow.Identity.Host.Api.Http;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Identity.Host.Api.Endpoints.Reactivation.GetReactivationOperation;

/// <summary>Чтение статуса операции реактивации (<c>GET /api/v1/users/{userId}/reactivation-operations/{operationId}</c>).</summary>
internal sealed class GetReactivationOperationEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/users/{userId:guid}/reactivation-operations/{operationId:guid}", static async (
                Guid userId,
                Guid operationId,
                AuthenticatedIdentityActor actor,
                HttpContext context,
                [FromServices] IQueryHandler<GetReactivationOperationQuery, ReactivationOperationView> handler,
                [FromServices] IdentityHttpResults results,
                CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var outcome = await handler.Handle(
                    new GetReactivationOperationQuery(actor.ActorId, userId, operationId),
                    cancellationToken);
                if (outcome.IsFailure)
                {
                    return results.FromDomainError(outcome.Error);
                }

                var operation = outcome.Value;
                return Results.Ok(new ApiResponse<ReactivationOperationResponse>(new ReactivationOperationResponse(
                    operation.Id,
                    operation.UserId,
                    operation.CompletedAt.HasValue ? "completed" : "pending",
                    operation.RequestedAt,
                    operation.CompletedAt,
                    operation.KeycloakEnabledAt,
                    operation.KeycloakFailure)));
            })
            .RequireAuthorization(IdentityAuthSchemes.AdminScheme)
            .WithName("GetUserReactivationOperation")
            .WithSummary("Возвращает долговечный статус административной операции согласованной реактивации")
            .WithTags(EndpointTags.Reactivation)
            .Produces<ApiResponse<ReactivationOperationResponse>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound);
    }

    private sealed record ReactivationOperationResponse(
        Guid OperationId,
        Guid UserId,
        string Status,
        DateTimeOffset RequestedAt,
        DateTimeOffset? CompletedAt,
        DateTimeOffset? KeycloakEnabledAt,
        string? KeycloakFailure);
}
