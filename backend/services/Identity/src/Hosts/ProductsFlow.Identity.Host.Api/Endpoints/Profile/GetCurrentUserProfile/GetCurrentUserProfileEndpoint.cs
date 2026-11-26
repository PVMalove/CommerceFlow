using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Application.Profile;
using ProductsFlow.Identity.Host.Api.Authentication;
using ProductsFlow.Identity.Host.Api.Http;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Identity.Host.Api.Endpoints.Profile.GetCurrentUserProfile;

/// <summary>Чтение минимального профиля пользователя для обменянного токена (<c>GET /api/v1/users/me</c>).</summary>
internal sealed class GetCurrentUserProfileEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/users/me", static async (
                AuthenticatedIdentityActor actor,
                HttpContext context,
                [FromServices] IQueryHandler<GetCurrentUserProfileQuery, UserProfileView> handler,
                [FromServices] IdentityHttpResults results,
                CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var outcome = await handler.Handle(new GetCurrentUserProfileQuery(actor.ActorId), cancellationToken);
                if (outcome.IsFailure)
                {
                    return outcome.Error.Type == ErrorType.NotFound
                        ? Results.NotFound()
                        : results.FromDomainError(outcome.Error);
                }

                var profile = outcome.Value;
                return Results.Ok(new ApiResponse<UserProfileResponse>(
                    new UserProfileResponse(profile.Id, profile.Role, profile.IsActive)));
            })
            .RequireAuthorization(IdentityAuthSchemes.ProfileScheme)
            .WithName("GetCurrentUserProfile")
            .WithSummary("Возвращает минимальный профиль текущего субъекта (id, role, is_active) без PII")
            .WithTags(EndpointTags.Profile)
            .Produces<ApiResponse<UserProfileResponse>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);
    }

    private sealed record UserProfileResponse(Guid Id, string Role, bool IsActive);
}
