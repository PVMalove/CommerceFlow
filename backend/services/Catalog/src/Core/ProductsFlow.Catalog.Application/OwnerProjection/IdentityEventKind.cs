namespace ProductsFlow.Catalog.Application.OwnerProjection;

/// <summary>
/// Поддерживаемые виды пользовательских событий из микросервиса Identity (обычный <c>enum</c> вместо магических строк).
/// </summary>
public enum IdentityEventKind
{
    /// <summary>
    /// Регистрация нового пользователя (<c>user.registered.v1</c>).
    /// </summary>
    Registered = 1,

    /// <summary>
    /// Активация пользователя (<c>user.activated.v1</c>).
    /// </summary>
    Activated = 2,

    /// <summary>
    /// Деактивация пользователя (<c>user.deactivated.v1</c>).
    /// </summary>
    Deactivated = 3,

    /// <summary>
    /// Изменение роли пользователя (<c>user.role_changed.v1</c>).
    /// </summary>
    RoleChanged = 4,

    /// <summary>
    /// Удаление пользователя (<c>user.deleted.v1</c>).
    /// </summary>
    Deleted = 5,

    /// <summary>
    /// Смена пароля без влияния на роль и активность (<c>user.password_changed.v1</c>).
    /// </summary>
    PasswordChanged = 6,

    /// <summary>Запрос на фиксацию барьера записи владельца.</summary>
    DeactivationRequested = 7
}
