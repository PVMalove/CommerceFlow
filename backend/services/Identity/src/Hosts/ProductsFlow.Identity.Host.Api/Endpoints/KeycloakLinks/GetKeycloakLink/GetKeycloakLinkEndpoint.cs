using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Application.KeycloakLinks;
using ProductsFlow.Identity.Host.Api.Authentication;
using ProductsFlow.Identity.Host.Api.Http;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Identity.Host.Api.Endpoints.KeycloakLinks.GetKeycloakLink;

/// <summary>Чтение доверенной привязки Keycloak (<c>GET /api/v1/users/{userId}/keycloak-link</c>).</summary>
internal sealed class GetKeycloakLinkEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/users/{userId:guid}/keycloak-link", static async (
                Guid userId,
                AuthenticatedIdentityActor actor,
                HttpContext context,
                [FromServices] IQueryHandler<GetKeycloakLinkQuery, KeycloakLinkView> handler,
                [FromServices] IdentityHttpResults results,
                CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var outcome = await handler.Handle(new GetKeycloakLinkQuery(actor.ActorId, userId), cancellationToken);
                if (outcome.IsFailure)
                {
                    return results.FromDomainError(outcome.Error);
                }

                var link = outcome.Value;
                return Results.Ok(new ApiResponse<KeycloakLinkResponse>(new KeycloakLinkResponse(
                    link.UserId, link.Issuer, link.Subject, link.CreatedAt, link.VerifiedAt)));
            })
            .RequireAuthorization(IdentityAuthSchemes.AdminScheme)
            .WithName("GetKeycloakLink")
            .WithSummary("Возвращает сохранённую доверенную привязку пользователя к Keycloak")
            .WithTags(EndpointTags.KeycloakLinks)
            .Produces<ApiResponse<KeycloakLinkResponse>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound);
    }

    private sealed record KeycloakLinkResponse(
        Guid UserId,
        string Issuer,
        Guid Subject,
        DateTimeOffset CreatedAt,
        DateTimeOffset? VerifiedAt);
}
