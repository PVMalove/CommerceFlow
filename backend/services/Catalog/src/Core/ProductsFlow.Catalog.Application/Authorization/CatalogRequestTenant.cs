namespace ProductsFlow.Catalog.Application.Authorization;

/// <summary>Область tenant, установленная транспортом для текущего запроса.</summary>
public sealed class CatalogRequestTenant
{
    /// <summary>Идентификатор tenant. Назначается после проверки контекста запроса.</summary>
    public Guid Id
    {
        get;
        set;
    }
}
