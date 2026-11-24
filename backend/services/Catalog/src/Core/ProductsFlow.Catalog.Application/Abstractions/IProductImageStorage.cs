namespace ProductsFlow.Catalog.Application.Abstractions;

/// <summary>
/// Хранилище бинарных изображений товаров в S3/MinIO.
/// Принимает <see cref="Stream"/> вместо <c>byte[]</c>, исключая попадание файлов (до 5 МБ) в Large Object Heap (LOH).
/// </summary>
public interface IProductImageStorage : IProductImageUrlBuilder
{
    /// <summary>
    /// Потоково загружает изображение товара в объектное хранилище.
    /// </summary>
    /// <param name="bucketName">Имя бакета S3/MinIO.</param>
    /// <param name="s3Key">Ключ объекта.</param>
    /// <param name="content">Читаемый поток байтов изображения (не буферизуется целиком в <c>byte[]</c>).</param>
    /// <param name="contentType">Проверенный MIME-тип изображения.</param>
    /// <param name="contentLength">Точный размер потока в байтах.</param>
    /// <param name="cancellationToken">Токен отмены загрузки.</param>
    /// <returns>Задача, завершающаяся после записи объекта в хранилище.</returns>
    Task PutObjectAsync(
        string bucketName,
        string s3Key,
        Stream content,
        string contentType,
        long contentLength,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет объект изображения из объектного хранилища.
    /// </summary>
    /// <param name="bucketName">Имя бакета S3/MinIO.</param>
    /// <param name="s3Key">Ключ удаляемого объекта.</param>
    /// <param name="cancellationToken">Токен отмены удаления.</param>
    /// <returns>Задача, завершающаяся после удаления объекта.</returns>
    Task DeleteObjectAsync(
        string bucketName,
        string s3Key,
        CancellationToken cancellationToken = default);
}
