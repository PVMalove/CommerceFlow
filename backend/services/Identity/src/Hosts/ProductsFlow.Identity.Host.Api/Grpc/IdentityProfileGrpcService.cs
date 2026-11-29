using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using ProductsFlow.Contracts.Grpc;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Application.Profile;
using ProductsFlow.Identity.Contracts.Grpc;
using ProductsFlow.Identity.Host.Api.Authentication;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Host.Api.Grpc;

/// <summary>
/// Серверная реализация gRPC-контракта <see cref="IdentityProfileService"/> (порт <c>8081</c>, HTTP/2 h2c)
/// для чтения минимального профиля субъекта из BFF с проверкой аудитории <c>identity-profile</c> и <c>azp</c>.
/// </summary>
[Authorize(AuthenticationSchemes = IdentityAuthSchemes.ProfileScheme, Policy = IdentityAuthSchemes.ProfileScheme)]
public sealed class IdentityProfileGrpcService(
    IQueryHandler<GetCurrentUserProfileQuery, UserProfileView> handler)
    : IdentityProfileService.IdentityProfileServiceBase
{
    private const string ErrorDomain = "productsflow.identity.v1";

    /// <inheritdoc />
    public override async Task<UserProfile> GetCurrentUserProfile(
        GetCurrentUserProfileRequest request,
        ServerCallContext context)
    {
        var feature = context.GetHttpContext().Features.Get<IIdentityActorFeature>();
        if (feature is null || feature.ActorId == Guid.Empty)
        {
            throw GrpcRichStatus.CreateException(
                StatusCode.Unauthenticated,
                "Требуется действительный делегированный токен профиля.",
                ErrorDomain,
                "UNAUTHENTICATED");
        }

        var outcome = await handler.Handle(
            new GetCurrentUserProfileQuery(feature.ActorId),
            context.CancellationToken);

        if (outcome.IsFailure)
        {
            var statusCode = outcome.Error.Type switch
            {
                ErrorType.NotFound => StatusCode.NotFound,
                ErrorType.Unauthorized => StatusCode.Unauthenticated,
                ErrorType.Forbidden => StatusCode.PermissionDenied,
                ErrorType.Validation => StatusCode.InvalidArgument,
                _ => StatusCode.Unavailable
            };

            var reason = string.IsNullOrWhiteSpace(outcome.Error.Code)
                ? "IDENTITY_ERROR"
                : outcome.Error.Code.ToUpperInvariant();
            throw GrpcRichStatus.CreateException(statusCode, outcome.Error.Description, ErrorDomain, reason);
        }

        var profile = outcome.Value;
        return new UserProfile
        {
            UserId = profile.Id.ToString("D"),
            Role = profile.Role,
            IsActive = profile.IsActive
        };
    }
}
