namespace ProductsFlow.Identity.Infrastructure.Persistence.Models;

/// <summary>
/// Сохранённые поля UserRow; доменные операции выполняются агрегатом.
/// </summary>
internal sealed class UserRow
{
    /// <summary>
    /// Идентификатор пользователя.
    /// </summary>
    public Guid Id
    {
        get;
        set;
    }

    /// <summary>
    /// Адрес электронной почты.
    /// </summary>
    public string Email
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Хеш пароля.
    /// </summary>
    public string PasswordHash
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Сохранённое имя роли.
    /// </summary>
    public string Role
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Активность учётной записи.
    /// </summary>
    public bool IsActive
    {
        get;
        set;
    }

    /// <summary>
    /// Признак обезличивания.
    /// </summary>
    public bool IsDeleted
    {
        get;
        set;
    }

    public Guid? PendingDeactivationId
    {
        get;
        set;
    }

    public Guid? PendingReactivationId
    {
        get;
        set;
    }

    public long Version
    {
        get;
        set;
    }

    /// <summary>
    /// Время последнего изменения UTC.
    /// </summary>
    public DateTimeOffset UpdatedAt
    {
        get;
        set;
    }
}
