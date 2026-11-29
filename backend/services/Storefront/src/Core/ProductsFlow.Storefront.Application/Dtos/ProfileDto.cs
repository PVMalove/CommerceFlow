namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Минимальный профиль текущего покупателя (<c>GET /me</c>).
/// </summary>
/// <param name="UserId">UUID покупателя.</param>
/// <param name="Role">Роль пользователя.</param>
/// <param name="IsActive">Признак активности учётной записи.</param>
public sealed record ProfileDto(string UserId, string Role, bool IsActive);
