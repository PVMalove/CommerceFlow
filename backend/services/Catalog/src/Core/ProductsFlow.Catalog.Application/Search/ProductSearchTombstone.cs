namespace ProductsFlow.Catalog.Application.Search;

/// <summary>
/// Минимальный tombstone для безопасного удаления документа товара из OpenSearch по ревизии.
/// </summary>
/// <param name="ProductId">Идентификатор удалённого товара.</param>
/// <param name="UserId">Идентификатор владельца товара.</param>
/// <param name="SearchRevision">Поисковая ревизия удаления.</param>
public sealed record ProductSearchTombstone(
    Guid ProductId,
    Guid UserId,
    int SearchRevision)
{
    /// <summary>Tenant ресурса или запроса. Null используется для доверенных legacy-операций.</summary>
    public Guid? TenantId
    {
        get;
        init;
    }
}
