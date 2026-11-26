namespace ProductsFlow.Catalog.Persistence.SqlServer.Transactions;

/// <summary>
/// Контекст инициатора и трассировки в рамках одной транзакции MS SQL Server (вынесен из <c>DbContext</c>
/// ради полной совместимости с <c>AddPooledDbContextFactory</c>).
/// </summary>
public sealed class SqlServerCatalogOperationContext
{
    /// <summary>
    /// Идентификатор инициатора операции либо <c>null</c> для фоновых сценариев.
    /// </summary>
    public Guid? ActorUserId
    {
        get;
        set;
    }

    /// <summary>
    /// Контекст распределённой трассировки W3C либо <c>null</c>.
    /// </summary>
    public string? TraceContext
    {
        get;
        set;
    }
}
