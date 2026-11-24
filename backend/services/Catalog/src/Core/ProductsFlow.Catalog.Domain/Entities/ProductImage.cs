using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Domain.Entities;

/// <summary>
/// Сущность метаданных изображения товара в объектном хранилище S3/MinIO, наследующая идентичность от <see cref="Entity{TId}"/>.
/// </summary>
public sealed class ProductImage : Entity<ProductId>
{
    private ProductImage(
        ProductId productId,
        string s3Key,
        ImageContentType contentType,
        ImageSizeBytes sizeBytes,
        DateTimeOffset createdAtUtc,
        DateTimeOffset updatedAtUtc) : base(productId)
    {
        S3Key = s3Key;
        ContentType = contentType;
        SizeBytes = sizeBytes;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = updatedAtUtc;
    }

    /// <summary>
    /// Идентификатор товара, которому принадлежит изображение (синоним <see cref="Entity{TId}.Id"/>).
    /// </summary>
    public ProductId ProductId => Id;

    /// <summary>
    /// Ключ объекта изображения в хранилище S3/MinIO.
    /// </summary>
    public string S3Key
    {
        get;
    }

    /// <summary>
    /// Проверенный MIME-тип изображения из белого списка.
    /// </summary>
    public ImageContentType ContentType
    {
        get;
    }

    /// <summary>
    /// Проверенный размер файла изображения в байтах.
    /// </summary>
    public ImageSizeBytes SizeBytes
    {
        get;
    }

    /// <summary>
    /// Время первичной загрузки изображения в UTC.
    /// </summary>
    public DateTimeOffset CreatedAtUtc
    {
        get;
    }

    /// <summary>
    /// Время последнего обновления метаданных изображения в UTC.
    /// </summary>
    public DateTimeOffset UpdatedAtUtc
    {
        get;
    }

    /// <summary>
    /// Создаёт сущность метаданных изображения после проверки всех доменных инвариантов.
    /// </summary>
    /// <param name="productId">Непустой идентификатор товара.</param>
    /// <param name="s3Key">Непустой ключ объекта в S3/MinIO.</param>
    /// <param name="contentType">MIME-тип из белого списка.</param>
    /// <param name="sizeBytes">Проверенный размер файла.</param>
    /// <param name="createdAtUtc">Явное время создания в UTC.</param>
    /// <param name="updatedAtUtc">Явное время обновления в UTC (не раньше <paramref name="createdAtUtc"/>).</param>
    /// <returns>Экземпляр <see cref="ProductImage"/> либо доменная ошибка.</returns>
    public static Result<ProductImage, DomainError> Create(
        ProductId productId,
        string s3Key,
        ImageContentType contentType,
        ImageSizeBytes sizeBytes,
        DateTimeOffset createdAtUtc,
        DateTimeOffset updatedAtUtc)
    {
        if (productId.IsEmpty)
        {
            return Result.Failure<ProductImage, DomainError>(ProductErrors.InvalidProductId());
        }

        if (string.IsNullOrWhiteSpace(s3Key))
        {
            return Result.Failure<ProductImage, DomainError>(ProductErrors.InvalidImageKey());
        }

        if (contentType is null)
        {
            return Result.Failure<ProductImage, DomainError>(ProductErrors.UnsupportedImageContentType());
        }

        if (sizeBytes.Value is < ImageSizeBytes.MinBytes or > ImageSizeBytes.MaxBytes)
        {
            return Result.Failure<ProductImage, DomainError>(ProductErrors.InvalidImageSize(ImageSizeBytes.MaxBytes));
        }

        if (createdAtUtc == default || updatedAtUtc == default || updatedAtUtc < createdAtUtc)
        {
            return Result.Failure<ProductImage, DomainError>(ProductErrors.InvalidTimestamp());
        }

        return Result.Success<ProductImage, DomainError>(
            new ProductImage(productId, s3Key, contentType, sizeBytes, createdAtUtc, updatedAtUtc));
    }

    /// <summary>
    /// Восстанавливает сущность метаданных изображения из доверенного хранилища с проверкой целостности.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="s3Key">Ключ объекта в S3/MinIO.</param>
    /// <param name="contentType">MIME-тип из белого списка.</param>
    /// <param name="sizeBytes">Размер файла в байтах.</param>
    /// <param name="createdAtUtc">Время создания в UTC.</param>
    /// <param name="updatedAtUtc">Время обновления в UTC.</param>
    /// <returns>Восстановленная сущность <see cref="ProductImage"/>.</returns>
    /// <exception cref="InvalidDataException">Сохранённые метаданные нарушают инварианты сущности.</exception>
    public static ProductImage Reconstitute(
        ProductId productId,
        string s3Key,
        ImageContentType contentType,
        ImageSizeBytes sizeBytes,
        DateTimeOffset createdAtUtc,
        DateTimeOffset updatedAtUtc)
    {
        var result = Create(productId, s3Key, contentType, sizeBytes, createdAtUtc, updatedAtUtc);
        if (result.IsFailure)
        {
            throw new InvalidDataException($"Stored product image metadata is invalid: {result.Error.Code}.");
        }

        return result.Value;
    }
}
