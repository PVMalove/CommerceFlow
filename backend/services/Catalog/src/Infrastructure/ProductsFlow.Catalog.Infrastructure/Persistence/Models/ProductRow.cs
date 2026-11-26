namespace ProductsFlow.Catalog.Infrastructure.Persistence.Models;

/// <summary>
/// Состояние товара для хранения и построения витрины.
/// </summary>
internal sealed class ProductRow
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
    } = "";

    /// <summary>
    /// Описание товара.
    /// </summary>
    public string Description
    {
        get;
        set;
    } = "";

    /// <summary>
    /// Цена в единицах валюты каталога.
    /// </summary>
    public double Price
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
    } = "";

    /// <summary>
    /// Идентификатор владельца.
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
    /// Версия поисковой проекции.
    /// </summary>
    public int SearchRevision
    {
        get;
        set;
    }

    /// <summary>
    /// Время создания в UTC.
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
