using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Images.Commands;
using ProductsFlow.Catalog.Domain.ValueObjects;

namespace ProductsFlow.Catalog.Api.Http;

/// <summary>
/// Результат потокового чтения загружаемого изображения (владеет арендованным буфером <see cref="PooledChunkedReadStream"/> при multipart).
/// </summary>
public sealed class ImageUploadPayload : IAsyncDisposable
{
    private readonly Stream? content;
    private readonly bool ownsStream;

    private ImageUploadPayload(
        Stream? content,
        long contentLengthBytes,
        string contentType,
        bool ownsStream,
        IResult? errorResult)
    {
        this.content = content;
        ContentLengthBytes = contentLengthBytes;
        ContentType = contentType;
        this.ownsStream = ownsStream;
        ErrorResult = errorResult;
    }

    /// <summary>
    /// Готовый транспортный отказ (<c>413</c>, <c>415</c>, <c>422</c>), если HTTP-поток некорректен; иначе <c>null</c>.
    /// </summary>
    public IResult? ErrorResult
    {
        get;
    }

    /// <summary>
    /// Точный размер загруженного содержимого в байтах.
    /// </summary>
    public long ContentLengthBytes
    {
        get;
    }

    /// <summary>
    /// Нормализованный MIME-тип (<c>image/jpeg</c>, <c>image/png</c>, <c>image/webp</c>).
    /// </summary>
    public string ContentType
    {
        get;
    }

    /// <summary>
    /// Преобразует считанный поток в прикладную команду <see cref="UpsertProductImageCommand"/>.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="actor">Аутентифицированный пользователь и исходный Bearer-токен.</param>
    /// <returns>Команда загрузки изображения.</returns>
    public UpsertProductImageCommand ToCommand(Guid productId, CatalogActor actor)
    {
        if (this.content is null)
        {
            throw new InvalidOperationException("Cannot create command from a failed image upload payload.");
        }

        return new UpsertProductImageCommand(productId, actor, this.content, ContentLengthBytes, ContentType);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        return this.ownsStream && this.content is not null
            ? this.content.DisposeAsync()
            : ValueTask.CompletedTask;
    }

    internal static ImageUploadPayload Success(Stream content, long length, string contentType, bool ownsStream) =>
        new(content, length, contentType, ownsStream, errorResult: null);

    internal static ImageUploadPayload Failed(IResult errorResult) =>
        new(content: null, contentLengthBytes: 0, contentType: string.Empty, ownsStream: false, errorResult);
}

/// <summary>
/// Транспортный адаптер потокового чтения изображений без временных файлов в <c>/tmp</c> (совместимо с <c>readOnlyRootFilesystem: true</c>)
/// и без аллокаций в LOH через <see cref="MultipartReader"/> + <see cref="PooledChunkedReadStream"/> либо прямой бинарный поток <c>image/*</c>.
/// </summary>
public sealed class ImageUploadReader(CatalogHttpResults results)
{
    /// <summary>
    /// Извлекает поток изображения, его точный размер и MIME-тип из HTTP-запроса.
    /// </summary>
    /// <param name="request">Входящий HTTP-запрос.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Объект <see cref="ImageUploadPayload"/>, требующий <c>await using</c> для возврата сегментов в <see cref="System.Buffers.ArrayPool{T}"/>.</returns>
    public async Task<ImageUploadPayload> ReadAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType))
        {
            return ImageUploadPayload.Failed(results.Failure(
                StatusCodes.Status415UnsupportedMediaType,
                "UNSUPPORTED_MEDIA_TYPE",
                "Ожидается multipart/form-data или бинарный image/* поток"));
        }

        if (mediaType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            return await ReadMultipartAsync(request.Body, mediaType, cancellationToken);
        }

        if (mediaType.MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return ReadDirectBinary(request, mediaType);
        }

        return ImageUploadPayload.Failed(results.Failure(
            StatusCodes.Status415UnsupportedMediaType,
            "UNSUPPORTED_MEDIA_TYPE",
            "Поддерживаются только multipart/form-data или image/jpeg, image/png, image/webp"));
    }

    private async Task<ImageUploadPayload> ReadMultipartAsync(
        Stream body,
        MediaTypeHeaderValue mediaType,
        CancellationToken cancellationToken)
    {
        var boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value;
        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 70)
        {
            return ImageUploadPayload.Failed(results.Validation([new("file", "Некорректный multipart boundary")]));
        }

        var reader = new MultipartReader(boundary, body);
        while (await reader.ReadNextSectionAsync(cancellationToken) is { } section)
        {
            if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                || !disposition.IsFileDisposition())
            {
                continue;
            }

            var (pooledStream, exceededLimit) = await PooledChunkedReadStream.ReadBoundedAsync(
                section.Body,
                ImageSizeBytes.MaxBytes,
                cancellationToken);

            if (exceededLimit)
            {
                return ImageUploadPayload.Failed(results.Failure(
                    StatusCodes.Status413PayloadTooLarge,
                    "PRODUCT_IMAGE_TOO_LARGE",
                    "Размер изображения превышает допустимый лимит"));
            }

            var partContentType = NormalizeMediaType(section.ContentType);
            return ImageUploadPayload.Success(pooledStream!, pooledStream!.Length, partContentType, ownsStream: true);
        }

        return ImageUploadPayload.Failed(results.Validation([
            new("file", "Файл изображения не найден в multipart-запросе")
        ]));
    }

    private ImageUploadPayload ReadDirectBinary(HttpRequest request, MediaTypeHeaderValue mediaType)
    {
        var contentLength = request.ContentLength ?? 0L;
        if (contentLength > ImageSizeBytes.MaxBytes)
        {
            return ImageUploadPayload.Failed(results.Failure(
                StatusCodes.Status413PayloadTooLarge,
                "PRODUCT_IMAGE_TOO_LARGE",
                "Размер изображения превышает допустимый лимит"));
        }

        return ImageUploadPayload.Success(
            request.Body,
            contentLength,
            mediaType.MediaType.Value ?? string.Empty,
            ownsStream: false);
    }

    private static string NormalizeMediaType(string? rawContentType) =>
        MediaTypeHeaderValue.TryParse(rawContentType, out var parsed)
            ? parsed.MediaType.Value ?? string.Empty
            : string.Empty;
}
