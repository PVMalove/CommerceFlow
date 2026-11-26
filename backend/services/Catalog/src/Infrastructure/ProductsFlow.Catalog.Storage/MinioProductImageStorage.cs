using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Util;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Domain.ValueObjects;

namespace ProductsFlow.Catalog.Storage;

/// <summary>
/// S3/MinIO-адаптер изображений Catalog на базе <c>AWSSDK.S3</c>:
/// использует два долгоживущих <c>Singleton</c>-клиента (<c>Endpoint</c> для внутренних операций и <c>PublicEndpoint</c>
/// для корректной AWS SigV4-подписи заголовка <c>Host</c>), потоковую загрузку без LOH (<see cref="PrefixedBoundedReadStream"/>
/// + проверка magic bytes) и синхронную CPU-подпись URL через <see cref="ValueTask{TResult}"/>.
/// </summary>
public sealed class MinioProductImageStorage(
    IAmazonS3 internalClient,
    IAmazonS3 publicSigningClient,
    IOptionsMonitor<CatalogStorageOptions> optionsMonitor,
    bool ownsClients = false) : IProductImageStorage, IDisposable
{
    /// <inheritdoc />
    public ValueTask<string> BuildPresignedUrlAsync(
        string bucketName,
        string s3Key,
        TimeSpan? expiresIn = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bucketName);
        ArgumentException.ThrowIfNullOrWhiteSpace(s3Key);
        cancellationToken.ThrowIfCancellationRequested();

        // Подпись AWS SigV4 (HMAC-SHA256) вычисляется полностью локально на CPU без сети →
        // ValueTask.FromResult(url) даёт 0 аллокаций Task<string> на каждую карточку каталога!
        var options = optionsMonitor.CurrentValue;
        var ttl = expiresIn ?? TimeSpan.FromSeconds(options.PresignedUrlTtlSeconds);
        var request = new GetPreSignedUrlRequest
        {
            BucketName = bucketName,
            Key = s3Key,
            Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.Add(ttl),
            Protocol = options.PublicEndpoint?.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) == true
                ? Protocol.HTTP
                : Protocol.HTTPS
        };

        var url = publicSigningClient.GetPreSignedURL(request);
        return ValueTask.FromResult(url);
    }

    /// <inheritdoc />
    public async Task PutObjectAsync(
        string bucketName,
        string s3Key,
        Stream content,
        string contentType,
        long contentLength,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bucketName);
        ArgumentException.ThrowIfNullOrWhiteSpace(s3Key);
        ArgumentNullException.ThrowIfNull(content);

        // Проверяем реальные magic bytes и ограничиваем максимальный размер потока против подмены Content-Length.
        await using var guardedStream = await ImageHeaderValidator.ValidateAndWrapAsync(
            content,
            contentType,
            contentLength,
            ImageSizeBytes.MaxBytes,
            cancellationToken);

        var request = new PutObjectRequest
        {
            BucketName = bucketName,
            Key = s3Key,
            InputStream = guardedStream,
            AutoCloseStream = false,
            ContentType = contentType,
            UseChunkEncoding = false
        };
        request.Headers.ContentLength = contentLength;

        await internalClient.PutObjectAsync(request, cancellationToken);
    }

    /// <inheritdoc />
    public async Task DeleteObjectAsync(
        string bucketName,
        string s3Key,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bucketName);
        ArgumentException.ThrowIfNullOrWhiteSpace(s3Key);

        try
        {
            await internalClient.DeleteObjectAsync(
                new DeleteObjectRequest { BucketName = bucketName, Key = s3Key },
                cancellationToken);
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound
                                                  || string.Equals(exception.ErrorCode, "NoSuchKey",
                                                      StringComparison.Ordinal)
                                                  || string.Equals(exception.ErrorCode, "NotFound",
                                                      StringComparison.Ordinal))
        {
            // Идемпотентное удаление: отсутствие объекта в S3 считается успехом.
        }
    }

    /// <summary>
    /// Гарантирует существование приватного бакета изображений при инициализации сервиса/мигратора.
    /// </summary>
    /// <param name="bucketName">Имя бакета (если <c>null</c> — берётся из <see cref="CatalogStorageOptions.BucketName"/>).</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Задача, завершающаяся после проверки или создания бакета.</returns>
    public async Task EnsureBucketExistsAsync(string? bucketName = null, CancellationToken cancellationToken = default)
    {
        var targetBucket = string.IsNullOrWhiteSpace(bucketName)
            ? optionsMonitor.CurrentValue.BucketName
            : bucketName;

        if (!await AmazonS3Util.DoesS3BucketExistV2Async(internalClient, targetBucket))
        {
            await internalClient.PutBucketAsync(new PutBucketRequest { BucketName = targetBucket }, cancellationToken);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (!ownsClients)
        {
            return;
        }

        internalClient.Dispose();
        publicSigningClient.Dispose();
    }
}
