using CSharpFunctionalExtensions;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Profile;

/// <summary>Обработчик запроса <see cref="GetCurrentUserProfileQuery"/>.</summary>
/// <param name="reader">Порт чтения минимального профиля Identity.</param>
public sealed class GetCurrentUserProfileQueryHandler(IIdentityProfileReader reader)
    : IQueryHandler<GetCurrentUserProfileQuery, UserProfileView>
{
    /// <inheritdoc />
    public Task<Result<UserProfileView, DomainError>> Handle(GetCurrentUserProfileQuery query, CancellationToken cancellationToken) =>
        reader.GetProfileAsync(query.UserId, cancellationToken);
}
