namespace ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Models;

/// <summary>
/// Строка проекции товара в MS SQL Server (<c>dbo.products</c>) с точной ценой <c>DECIMAL(18, 2)</c>.
/// </summary>
public sealed class SqlServerProductRow
{
    /// <summary>
    /// Идентификатор товара.
    /// </summary>
    public Guid Id
    {
        get;
        set;
    }

    /// <summary>
    /// Название товара.
    /// </summary>
    public string Name
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Описание товара.
    /// </summary>
    public string Description
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Точная десятичная цена в рублях (<c>DECIMAL(18, 2)</c>).
    /// </summary>
    public decimal Price
    {
        get;
        set;
    }

    /// <summary>
    /// Категория товара.
    /// </summary>
    public string Category
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Идентификатор владельца товара.
    /// </summary>
    public Guid UserId
    {
        get;
        set;
    }

    /// <summary>
    /// Признак активности товара.
    /// </summary>
    public bool IsActive
    {
        get;
        set;
    }

    /// <summary>
    /// Монотонная поисковая ревизия для внешнего версионирования OpenSearch.
    /// </summary>
    public int SearchRevision
    {
        get;
        set;
    }

    /// <summary>
    /// Время создания товара в UTC.
    /// </summary>
    public DateTimeOffset CreatedAt
    {
        get;
        set;
    }

    /// <summary>Tenant ресурса. Пустое значение допускается у архивных записей до backfill.</summary>
    public Guid? TenantId
    {
        get;
        set;
    }
}
