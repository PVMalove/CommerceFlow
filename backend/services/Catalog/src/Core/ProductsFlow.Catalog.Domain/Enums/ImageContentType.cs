using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Domain.Primitives;

namespace ProductsFlow.Catalog.Domain.Enums;

/// <summary>
/// Белый список допустимых MIME-типов изображений товаров в каталоге (Smart Enum).
/// </summary>
public sealed class ImageContentType : Enumeration
{
    /// <summary>
    /// Изображение JPEG (<c>image/jpeg</c>).
    /// </summary>
    public static readonly ImageContentType Jpeg = new(1, "image/jpeg", ".jpg");

    /// <summary>
    /// Изображение PNG (<c>image/png</c>).
    /// </summary>
    public static readonly ImageContentType Png = new(2, "image/png", ".png");

    /// <summary>
    /// Изображение WebP (<c>image/webp</c>).
    /// </summary>
    public static readonly ImageContentType Webp = new(3, "image/webp", ".webp");

    private ImageContentType(int id, string name, string fileExtension) : base(id, name)
    {
        FileExtension = fileExtension;
    }

    /// <summary>
    /// Каноническое расширение файла для данного MIME-типа.
    /// </summary>
    public string FileExtension
    {
        get;
    }

    /// <summary>
    /// Проверяет и возвращает допустимый MIME-тип изображения из белого списка без регистрозависимости.
    /// </summary>
    /// <param name="contentType">Строковое значение заголовка <c>Content-Type</c>.</param>
    /// <returns>Экземпляр <see cref="ImageContentType"/> либо ошибку неподдерживаемого формата.</returns>
    public static Result<ImageContentType, DomainError> Create(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return Result.Failure<ImageContentType, DomainError>(ProductErrors.UnsupportedImageContentType());
        }

        var normalized = contentType.Trim().ToLowerInvariant();
        if (TryFromName<ImageContentType>(normalized, out var matched))
        {
            return Result.Success<ImageContentType, DomainError>(matched);
        }

        return Result.Failure<ImageContentType, DomainError>(ProductErrors.UnsupportedImageContentType());
    }
}
