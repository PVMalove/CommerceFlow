namespace ProductsFlow.Catalog.ReadModel.Postgres.Schema;

internal sealed class CatalogCardSaleEventRow
{
    public Guid ProductId
    {
        get;
        set;
    }

    public long OrderEventId
    {
        get;
        set;
    }
}
