using ProductsFlow.Identity.Contracts.Grpc;

namespace ProductsFlow.Storefront.Application.Abstractions;

/// <summary>
/// Клиентский порт к внутреннему gRPC-сервису <c>IdentityProfileService</c>.
/// </summary>
public interface IBffIdentityClient
{
    /// <summary>Читает минимальный профиль текущего субъекта по делегированному токену.</summary>
    Task<UserProfile> GetCurrentUserProfileAsync(
        string identityProfileBearerToken,
        CancellationToken cancellationToken);
}
