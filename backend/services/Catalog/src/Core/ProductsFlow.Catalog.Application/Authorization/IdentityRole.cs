namespace ProductsFlow.Catalog.Application.Authorization;

/// <summary>
/// Роли пользователей Identity, значимые для авторизации в Catalog (обычный <c>enum</c> вместо магических строк).
/// </summary>
public enum IdentityRole
{
    /// <summary>
    /// Обычный пользователь (<c>user</c>).
    /// </summary>
    User = 1,

    /// <summary>
    /// Администратор платформы (<c>admin</c>).
    /// </summary>
    Admin = 2
}
