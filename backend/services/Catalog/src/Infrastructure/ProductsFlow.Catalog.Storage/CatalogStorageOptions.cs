using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Catalog.Storage;

/// <summary>
/// Параметры объектного хранилища MinIO / S3 для изображений товаров Catalog.
/// </summary>
public sealed class CatalogStorageOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "CatalogStorage";

    /// <summary>
    /// Внутренний адрес S3/MinIO для операций загрузки и удаления внутри кластера.
    /// </summary>
    [Required]
    public Uri? Endpoint
    {
        get;
        set;
    }

    /// <summary>
    /// Публичный адрес, используемый при формировании AWS SigV4 presigned URL для браузеров клиентов.
    /// </summary>
    [Required]
    public Uri? PublicEndpoint
    {
        get;
        set;
    }

    /// <summary>
    /// Имя приватного bucket для изображений товаров.
    /// </summary>
    [Required]
    public string BucketName
    {
        get;
        set;
    } = "product-chunks";

    /// <summary>
    /// Ключ доступа S3/MinIO (передаётся через переменные окружения или секреты).
    /// </summary>
    [Required]
    public string AccessKey
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Секретный ключ S3/MinIO (передаётся через переменные окружения или секреты).
    /// </summary>
    [Required]
    public string SecretKey
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Срок действия presigned URL в секундах.
    /// </summary>
    [Range(30, 3600)]
    public int PresignedUrlTtlSeconds
    {
        get;
        set;
    } = 300;

    /// <summary>
    /// Префикс общих seed-объектов, защищённых от удаления.
    /// </summary>
    [Required]
    public string SeedKeyPrefix
    {
        get;
        set;
    } = "seed/";

    /// <summary>
    /// Использовать path-style адресацию (обязательно для MinIO).
    /// </summary>
    public bool ForcePathStyle
    {
        get;
        set;
    } = true;
}
