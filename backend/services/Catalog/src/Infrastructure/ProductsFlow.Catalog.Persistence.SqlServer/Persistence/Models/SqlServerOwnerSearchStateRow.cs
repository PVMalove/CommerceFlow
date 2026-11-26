namespace ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Models;

/// <summary>
/// Локальное состояние активности владельца для поискового воркера в MS SQL Server (<c>dbo.search_owner_state</c>).
/// </summary>
public sealed class SqlServerOwnerSearchStateRow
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
    /// Последний известный статус активности владельца.
    /// </summary>
    public bool IsActive
    {
        get;
        set;
    }

    /// <summary>
    /// Монотонный номер outbox события Identity.
    /// </summary>
    public long LastAppliedOutboxId
    {
        get;
        set;
    }
}
