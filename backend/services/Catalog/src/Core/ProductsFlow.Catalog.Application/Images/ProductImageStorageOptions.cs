using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Catalog.Application.Images;

/// <summary>
/// Параметры бакета и подписанных ссылок для изображений товаров.
/// Инжектируется через <c>IOptionsMonitor&lt;ProductImageStorageOptions&gt;</c> (Singleton, hot-reload без штрафа на запрос).
/// </summary>
public sealed class ProductImageStorageOptions
{
    /// <summary>
    /// Секция конфигурации для настроек хранилища изображений.
    /// </summary>
    public const string SectionName = "CatalogStorage";

    /// <summary>
    /// Имя бакета S3/MinIO для изображений товаров.
    /// </summary>
    [Required]
    public string BucketName
    {
        get;
        set;
    } = "catalog-images";

    /// <summary>
    /// Срок жизни временного подписанного URL изображения.
    /// </summary>
    public TimeSpan PresignedUrlExpiry
    {
        get;
        set;
    } = TimeSpan.FromHours(1);

    /// <summary>
    /// Префикс общих seed-объектов в S3, которые не удаляются при замене или удалении картинки товара.
    /// </summary>
    [Required]
    public string SeedKeyPrefix
    {
        get;
        set;
    } = "seed/";
}
