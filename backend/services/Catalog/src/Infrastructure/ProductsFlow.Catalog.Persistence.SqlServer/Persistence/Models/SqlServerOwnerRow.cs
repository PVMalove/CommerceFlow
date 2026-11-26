namespace ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Models;

/// <summary>
/// Локальная проекция владельцев из Identity в MS SQL Server (<c>dbo.owner_read_model</c>).
/// </summary>
public sealed class SqlServerOwnerRow
{
    /// <summary>
    /// Идентификатор пользователя-владельца.
    /// </summary>
    public Guid UserId
    {
        get;
        set;
    }

    /// <summary>
    /// Роль пользователя (<c>user</c> или <c>admin</c>).
    /// </summary>
    public string Role
    {
        get;
        set;
    } = "user";

    /// <summary>
    /// Признак активности аккаунта.
    /// </summary>
    public bool IsActive
    {
        get;
        set;
    }

    /// <summary>
    /// Максимальный применённый номер outbox Identity.
    /// </summary>
    public long LastAppliedOutboxId
    {
        get;
        set;
    }

    /// <summary>
    /// Независимая версия поля роли (<c>-1</c>, если роль ещё не приходила).
    /// </summary>
    public long? RoleVersion
    {
        get;
        set;
    }

    /// <summary>
    /// Независимая версия поля активности (<c>-1</c>, если статус ещё не приходил).
    /// </summary>
    public long? ActivityVersion
    {
        get;
        set;
    }
}
