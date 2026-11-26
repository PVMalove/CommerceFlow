namespace ProductsFlow.Catalog.Infrastructure.Persistence.Models;

/// <summary>
/// Метаданные единственного изображения товара в объектном хранилище.
/// </summary>
internal sealed class ProductImageRow
{
    /// <summary>
    /// Идентификатор метаданных.
    /// </summary>
    public long Id
    {
        get;
        set;
    }

    /// <summary>
    /// Идентификатор товара.
    /// </summary>
    public Guid ProductId
    {
        get;
        set;
    }

    /// <summary>
    /// Ключ изображения в объектном хранилище.
    /// </summary>
    public string S3Key
    {
        get;
        set;
    } = "";

    /// <summary>
    /// MIME-тип изображения.
    /// </summary>
    public string ContentType
    {
        get;
        set;
    } = "";

    /// <summary>
    /// Размер изображения в байтах.
    /// </summary>
    public int SizeBytes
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

    /// <summary>
    /// Время последнего изменения в UTC.
    /// </summary>
    public DateTimeOffset UpdatedAt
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
