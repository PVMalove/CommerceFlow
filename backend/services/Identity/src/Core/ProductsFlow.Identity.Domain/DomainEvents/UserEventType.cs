using ProductsFlow.Kernel.Domain.Primitives;

namespace ProductsFlow.Identity.Domain.DomainEvents;

/// <summary>
/// Smart Enum версионированных доменных событий учётных записей Identity (на базе <see cref="Enumeration"/>).
/// </summary>
public sealed class UserEventType : Enumeration
{
    /// <summary>Регистрация нового пользователя.</summary>
    public static readonly UserEventType Registered = new(1, "user.registered.v1");

    /// <summary>Смена пароля пользователя.</summary>
    public static readonly UserEventType PasswordChanged = new(2, "user.password_changed.v1");

    /// <summary>Запрос деактивации (старт двухфазного барьера Catalog + Keycloak).</summary>
    public static readonly UserEventType DeactivationRequested = new(3, "user.deactivation_requested.v1");

    /// <summary>Финальное подтверждение деактивации после барьера Catalog и отзыва Keycloak.</summary>
    public static readonly UserEventType Deactivated = new(4, "user.deactivated.v1");

    /// <summary>Активация или подтверждённая согласованная реактивация пользователя.</summary>
    public static readonly UserEventType Activated = new(5, "user.activated.v1");

    /// <summary>Необратимое удаление и обезличивание учётной записи.</summary>
    public static readonly UserEventType Deleted = new(6, "user.deleted.v1");

    /// <summary>Изменение роли пользователя.</summary>
    public static readonly UserEventType RoleChanged = new(7, "user.role_changed.v1");

    private UserEventType(int id, string name) : base(id, name)
    {
    }
}
