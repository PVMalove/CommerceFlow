using ProductsFlow.Catalog.Domain.Enums;

namespace ProductsFlow.Catalog.Storage;

/// <summary>
/// Проверяет реальные сигнатуры байтов (magic bytes) загружаемого изображения (JPEG, PNG, WebP)
/// по первым 12 байтам без загрузки всего файла в память (0 LOH) и возвращает <see cref="PrefixedBoundedReadStream"/>.
/// Защищает объектное хранилище от переименованных исполняемых/скриптовых файлов с поддельным <c>Content-Type</c>.
/// </summary>
public static class ImageHeaderValidator
{
    /// <summary>
    /// Минимальный размер буфера заголовка для проверки JPEG, PNG и WebP.
    /// </summary>
    public const int HeaderLength = 12;

    private static ReadOnlySpan<byte> JpegSignature => [0xFF, 0xD8, 0xFF];
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static ReadOnlySpan<byte> RiffSignature => "RIFF"u8;
    private static ReadOnlySpan<byte> WebpSignature => "WEBP"u8;

    /// <summary>
    /// Проверяет, соответствуют ли байты заголовка объявленному MIME-типу <paramref name="contentType"/>.
    /// </summary>
    /// <param name="header">Первые байты файла (до 12 байт).</param>
    /// <param name="contentType">Заявленный тип изображения из белого списка <see cref="ImageContentType"/>.</param>
    /// <returns><c>true</c>, если сигнатура совпадает с заявленным типом.</returns>
    public static bool MatchesMagicBytes(ReadOnlySpan<byte> header, ImageContentType contentType)
    {
        ArgumentNullException.ThrowIfNull(contentType);

        if (contentType == ImageContentType.Jpeg)
        {
            return header.Length >= JpegSignature.Length && header[..JpegSignature.Length].SequenceEqual(JpegSignature);
        }

        if (contentType == ImageContentType.Png)
        {
            return header.Length >= PngSignature.Length && header[..PngSignature.Length].SequenceEqual(PngSignature);
        }

        if (contentType == ImageContentType.Webp)
        {
            return header.Length >= HeaderLength
                   && header[..4].SequenceEqual(RiffSignature)
                   && header[8..12].SequenceEqual(WebpSignature);
        }

        return false;
    }

    /// <summary>
    /// Асинхронно читает до 12 байт из <paramref name="stream"/>, проверяет magic bytes для <paramref name="declaredContentType"/>
    /// и оборачивает поток в <see cref="PrefixedBoundedReadStream"/> с жёстким лимитом <paramref name="maxBytes"/>.
    /// </summary>
    /// <param name="stream">Исходный поток изображения (может быть non-seekable).</param>
    /// <param name="declaredContentType">Объявленный MIME-тип.</param>
    /// <param name="declaredLength">Заявленная длина потока в байтах.</param>
    /// <param name="maxBytes">Жёсткий лимит размера в байтах.</param>
    /// <param name="cancellationToken">Токен отмены чтения.</param>
    /// <returns>Готовый к потоковой отправке в S3 защищённый поток.</returns>
    /// <exception cref="InvalidDataException">Заголовок файла не соответствует заявленному MIME-типу или размер превышает лимит.</exception>
    public static async Task<PrefixedBoundedReadStream> ValidateAndWrapAsync(
        Stream stream,
        string declaredContentType,
        long declaredLength,
        long maxBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (declaredLength <= 0 || declaredLength > maxBytes)
        {
            throw new InvalidDataException($"Declared image length {declaredLength} is outside 1..{maxBytes} bytes.");
        }

        var contentTypeResult = ImageContentType.Create(declaredContentType);
        if (contentTypeResult.IsFailure)
        {
            throw new InvalidDataException($"Unsupported image media type '{declaredContentType}'.");
        }

        var prefix = new byte[HeaderLength];
        var read = await stream.ReadAtLeastAsync(prefix, HeaderLength, throwOnEndOfStream: false, cancellationToken);
        if (!MatchesMagicBytes(prefix.AsSpan(0, read), contentTypeResult.Value))
        {
            throw new InvalidDataException(
                $"Uploaded file signature does not match declared media type '{declaredContentType}'.");
        }

        return new PrefixedBoundedReadStream(prefix, read, stream, maxBytes, declaredLength);
    }
}
