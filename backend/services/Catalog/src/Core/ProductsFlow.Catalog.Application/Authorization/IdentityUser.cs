namespace ProductsFlow.Catalog.Application.Authorization;

/// <summary>
/// Состояние пользователя, полученное от Identity для проверки полномочий.
/// </summary>
/// <param name="Id">Идентификатор субъекта токена.</param>
/// <param name="Role">Роль Identity: <c>user</c> или <c>admin</c>.</param>
/// <param name="IsActive">Признак активности учётной записи.</param>
public sealed record IdentityUser(Guid Id, string Role, bool IsActive);
