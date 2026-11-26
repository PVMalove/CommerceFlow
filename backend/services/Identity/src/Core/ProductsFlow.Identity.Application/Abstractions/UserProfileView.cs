namespace ProductsFlow.Identity.Application.Abstractions;

/// <summary>Минимальный профиль пользователя для межсервисного обмена (<c>GET /api/v1/users/me</c>).</summary>
/// <param name="Id">Доменный идентификатор пользователя.</param>
/// <param name="Role">Роль пользователя в нижнем регистре.</param>
/// <param name="IsActive">Признак активности учётной записи.</param>
public sealed record UserProfileView(Guid Id, string Role, bool IsActive);
