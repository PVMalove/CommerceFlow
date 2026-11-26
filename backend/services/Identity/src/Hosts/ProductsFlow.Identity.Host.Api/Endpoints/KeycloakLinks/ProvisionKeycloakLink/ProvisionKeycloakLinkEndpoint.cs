using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Application.KeycloakLinks;
using ProductsFlow.Identity.Host.Api.Authentication;
using ProductsFlow.Identity.Host.Api.Http;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Security.Identity.Configuration;

namespace ProductsFlow.Identity.Host.Api.Endpoints.KeycloakLinks.ProvisionKeycloakLink;

/// <summary>Административный provisioning привязки Keycloak (<c>PUT /api/v1/users/{userId}/keycloak-link</c>).</summary>
internal sealed class ProvisionKeycloakLinkEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("/api/v1/users/{userId:guid}/keycloak-link", static async (
                Guid userId,
                ProvisionKeycloakLinkRequest body,
                AuthenticatedIdentityActor actor,
                HttpContext context,
                [FromServices] ICommandHandler<ProvisionKeycloakLinkCommand, ProvisionKeycloakLinkView> handler,
                [FromServices] IOptionsMonitor<IdentityTokenOptions> tokenOptions,
                [FromServices] IdentityHttpResults results,
                CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var outcome = await handler.Handle(
                    new ProvisionKeycloakLinkCommand(userId, body.Issuer ?? string.Empty, body.Subject, actor.ActorId,
                        tokenOptions.CurrentValue.Issuer),
                    cancellationToken);
                if (outcome.IsFailure)
                {
                    return results.FromDomainError(outcome.Error);
                }

                var provisioned = outcome.Value;
                var payload = new ApiResponse<ProvisionedKeycloakLinkResponse>(new ProvisionedKeycloakLinkResponse(
                    provisioned.Link.UserId,
                    provisioned.Link.Issuer,
                    provisioned.Link.Subject,
                    provisioned.Link.CreatedAt,
                    provisioned.Link.VerifiedAt,
                    provisioned.ReconciliationId));
                return provisioned.Created
                    ? Results.Created($"/api/v1/users/{userId:D}/keycloak-link", payload)
                    : Results.Ok(payload);
            })
            .RequireAuthorization(IdentityAuthSchemes.AdminScheme)
            .WithName("ProvisionKeycloakLink")
            .WithSummary("Фиксирует доверенную связь пользователя с субъектом Keycloak и ставит сверку")
            .WithTags(EndpointTags.KeycloakLinks)
            .Produces<ApiResponse<ProvisionedKeycloakLinkResponse>>(StatusCodes.Status201Created)
            .Produces<ApiResponse<ProvisionedKeycloakLinkResponse>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status409Conflict);
    }

    private sealed record ProvisionedKeycloakLinkResponse(
        Guid UserId,
        string Issuer,
        Guid Subject,
        DateTimeOffset CreatedAt,
        DateTimeOffset? VerifiedAt,
        Guid? ReconciliationId);
}
