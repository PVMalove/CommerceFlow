namespace ProductsFlow.Catalog.ReadModel.Postgres.Schema;

internal sealed class CatalogCardOwnerRow
{
    public Guid Id
    {
        get;
        set;
    }

    public string? Role
    {
        get;
        set;
    }

    public bool? IsActive
    {
        get;
        set;
    }

    public long RoleVersion
    {
        get;
        set;
    }

    public long ActivityVersion
    {
        get;
        set;
    }
}
