using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Domain.Aggregates;

/// <summary>
/// Ошибки операций учётной записи с устойчивыми кодами для клиентов.
/// </summary>
public static class UserErrors
{
    /// <summary>
    /// Возвращает ошибку: Пользователь деактивирован.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError UserDeactivated() =>
        DomainError.Forbidden("user_deactivated", "Пользователь деактивирован");

    /// <summary>
    /// Возвращает ошибку: Пользователь уже деактивирован.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError AlreadyDeactivated() =>
        DomainError.Conflict("already_deactivated", "Пользователь уже деактивирован");

    /// <summary>Операция деактивации ожидает подтверждения Catalog и Keycloak.</summary>
    public static DomainError DeactivationPending() =>
        DomainError.Conflict("deactivation_pending", "Деактивация ожидает подтверждения Catalog");

    /// <summary>Операция реактивации ожидает подтверждения Keycloak.</summary>
    public static DomainError ReactivationPending() =>
        DomainError.Conflict("reactivation_pending", "Реактивация ожидает подтверждения Keycloak");

    /// <summary>
    /// Возвращает ошибку: Удалённая учётная запись не может быть активирована.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError UserDeleted() =>
        DomainError.Forbidden("user_deleted", "Удалённая учётная запись не может быть активирована");

    /// <summary>
    /// Возвращает ошибку: Пользователь уже активен.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError AlreadyActive() => DomainError.Conflict("already_active", "Пользователь уже активен");

    /// <summary>
    /// Возвращает ошибку: Учётная запись уже удалена.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError AlreadyDeleted() => DomainError.Conflict("already_deleted", "Учётная запись уже удалена");

    /// <summary>
    /// Возвращает ошибку: Пользователь уже имеет эту роль.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError RoleUnchanged() =>
        DomainError.Conflict("role_unchanged", "Пользователь уже имеет эту роль");
}
