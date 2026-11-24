namespace ProductsFlow.Catalog.Application.Abstractions;

/// <summary>
/// Узкий интерфейс генерации временных подписанных URL изображений (ISP: отделён от загрузки/удаления объектов).
/// Возвращает <see cref="ValueTask{TResult}"/>, так как подпись S3 SigV4 вычисляется локально на CPU без сетевого I/O
/// (0 аллокаций <see cref="Task{TResult}"/> на каждую карточку в странице каталога).
/// </summary>
public interface IProductImageUrlBuilder
{
    /// <summary>
    /// Формирует временный подписанный URL на чтение объекта изображения.
    /// </summary>
    /// <param name="bucketName">Имя бакета S3/MinIO.</param>
    /// <param name="s3Key">Ключ объекта изображения.</param>
    /// <param name="expiresIn">Срок действия ссылки либо <c>null</c> для значения по умолчанию из конфигурации.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Подписанный URL изображения.</returns>
    ValueTask<string> BuildPresignedUrlAsync(
        string bucketName,
        string s3Key,
        TimeSpan? expiresIn = null,
        CancellationToken cancellationToken = default);
}
