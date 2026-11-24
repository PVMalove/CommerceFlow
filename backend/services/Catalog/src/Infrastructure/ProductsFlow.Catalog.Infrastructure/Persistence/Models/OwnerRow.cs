namespace ProductsFlow.Catalog.Infrastructure.Persistence.Models;

/// <summary>
/// Последнее известное состояние владельца с версией события Identity.
/// </summary>
internal sealed class OwnerRow
{
    /// <summary>
    /// Идентификатор владельца.
    /// </summary>
    public Guid UserId
    {
        get;
        set;
    }

    /// <summary>
    /// Последняя известная роль владельца.
    /// </summary>
    public string Role
    {
        get;
        set;
    } = "";

    /// <summary>
    /// Последний известный признак активности.
    /// </summary>
    public bool IsActive
    {
        get;
        set;
    }

    /// <summary>
    /// Версия события Identity; <c>0</c> означает синхронный добор.
    /// </summary>
    public long LastAppliedOutboxId
    {
        get;
        set;
    }

    /// <summary>
    /// Версия роли; <c>-1</c> означает неизвестное поле, <c>null</c> — прежнюю схему с общей версией.
    /// </summary>
    public long? RoleVersion
    {
        get;
        set;
    }

    /// <summary>
    /// Версия активности; <c>-1</c> означает неизвестное поле, <c>null</c> — прежнюю схему с общей версией.
    /// </summary>
    public long? ActivityVersion
    {
        get;
        set;
    }
}
