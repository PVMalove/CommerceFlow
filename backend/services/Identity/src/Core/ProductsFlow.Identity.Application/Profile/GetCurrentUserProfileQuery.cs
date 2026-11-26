using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Profile;

/// <summary>Запрос чтения минимального профиля текущего пользователя (без email и пароля).</summary>
/// <param name="UserId">Идентификатор подтверждённого субъекта.</param>
public sealed record GetCurrentUserProfileQuery(Guid UserId) : IQuery<UserProfileView>;
