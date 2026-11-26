namespace ProductsFlow.Catalog.Domain.UnitOfWork;

/// <summary>Доверенная запись членства субъекта в tenant. Управляется административным контуром.</summary>
public sealed class CatalogTenantMembership
{
    /// <summary>Идентификатор tenant.</summary>
    public Guid TenantId
    {
        get;
        init;
    }

    /// <summary>Доменный идентификатор пользователя.</summary>
    public Guid UserId
    {
        get;
        init;
    }
}
