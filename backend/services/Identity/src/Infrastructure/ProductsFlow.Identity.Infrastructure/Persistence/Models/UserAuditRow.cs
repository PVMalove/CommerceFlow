namespace ProductsFlow.Identity.Infrastructure.Persistence.Models;

/// <summary>
/// Сохранённые поля UserAuditRow; доменные операции выполняются агрегатом.
/// </summary>
internal sealed class UserAuditRow
{
    /// <summary>
    /// Идентификатор записи аудита.
    /// </summary>
    public long Id
    {
        get;
        set;
    }

    /// <summary>
    /// Изменяемый пользователь.
    /// </summary>
    public Guid UserId
    {
        get;
        set;
    }

    /// <summary>
    /// Инициатор изменения.
    /// </summary>
    public Guid ActorUserId
    {
        get;
        set;
    }

    /// <summary>
    /// Имя операции.
    /// </summary>
    public string Action
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Описание изменения без секретов.
    /// </summary>
    public string Description
    {
        get;
        set;
    } = null!;
}
