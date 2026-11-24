using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Domain.ValueObjects;

/// <summary>
/// Проверенный размер файла изображения товара в байтах (защищает хранилище и память от пустых и слишком больших файлов).
/// </summary>
public readonly record struct ImageSizeBytes : IComparable<ImageSizeBytes>
{
    /// <summary>
    /// Минимально допустимый размер изображения (1 байт).
    /// </summary>
    public const int MinBytes = 1;

    /// <summary>
    /// Максимально допустимый размер изображения (5 МБ).
    /// </summary>
    public const int MaxBytes = 5 * 1024 * 1024;

    private ImageSizeBytes(int value)
    {
        Value = value;
    }

    /// <summary>
    /// Размер файла изображения в байтах.
    /// </summary>
    public int Value
    {
        get;
    }

    /// <summary>
    /// Создаёт размер изображения после проверки диапазона от <see cref="MinBytes"/> до <see cref="MaxBytes"/>.
    /// </summary>
    /// <param name="sizeBytes">Размер файла в байтах.</param>
    /// <returns>Валидный <see cref="ImageSizeBytes"/> либо ошибка <c>invalid_image_size</c>.</returns>
    public static Result<ImageSizeBytes, DomainError> Create(int sizeBytes)
    {
        if (sizeBytes is < MinBytes or > MaxBytes)
        {
            return Result.Failure<ImageSizeBytes, DomainError>(ProductErrors.InvalidImageSize(MaxBytes));
        }

        return Result.Success<ImageSizeBytes, DomainError>(new ImageSizeBytes(sizeBytes));
    }

    /// <inheritdoc/>
    public int CompareTo(ImageSizeBytes other)
    {
        return Value.CompareTo(other.Value);
    }

    /// <inheritdoc/>
    public override string ToString()
    {
        return Value.ToString();
    }
}
