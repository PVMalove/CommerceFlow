namespace ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Models;

/// <summary>
/// Метаданные изображения товара в MS SQL Server (<c>dbo.product_images</c>).
/// </summary>
public sealed class SqlServerProductImageRow
{
    /// <summary>
    /// Идентификатор товара (первичный и внешний ключ 1-к-1).
    /// </summary>
    public Guid ProductId
    {
        get;
        set;
    }

    /// <summary>
    /// Ключ объекта в S3/MinIO.
    /// </summary>
    public string S3Key
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Проверенный MIME-тип изображения.
    /// </summary>
    public string ContentType
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Размер файла в байтах.
    /// </summary>
    public int SizeBytes
    {
        get;
        set;
    }

    /// <summary>
    /// Время первичной загрузки в UTC.
    /// </summary>
    public DateTimeOffset CreatedAt
    {
        get;
        set;
    }

    /// <summary>
    /// Время последнего обновления в UTC.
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
