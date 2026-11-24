using FluentValidation;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Catalog.Application.Images.Commands;

/// <summary>
/// Валидатор FluentValidation для <see cref="UpsertProductImageCommand"/>: проверяет поток, MIME-тип (через <see cref="ImageContentType"/>)
/// и лимит размера (через <see cref="ImageSizeBytes"/>) до обращения к БД, Identity и S3/MinIO.
/// </summary>
public sealed class UpsertProductImageCommandValidator : AbstractValidator<UpsertProductImageCommand>
{
    /// <summary>
    /// Инициализирует упорядоченные правила валидации загружаемого изображения (с остановкой на первом нарушении).
    /// </summary>
    public UpsertProductImageCommandValidator()
    {
        ClassLevelCascadeMode = CascadeMode.Stop;

        RuleFor(command => command.Content)
            .Must(stream => stream is not null && stream.CanRead)
            .WithDomainError(CatalogApplicationErrors.InvalidImageStream());

        RuleFor(command => command.ContentType)
            .Must(contentType => ImageContentType.Create(contentType).IsSuccess)
            .WithDomainError(CatalogApplicationErrors.UnsupportedImageMediaType());

        RuleFor(command => command.ContentLengthBytes)
            .LessThanOrEqualTo(ImageSizeBytes.MaxBytes)
            .WithDomainError(CatalogApplicationErrors.ImageTooLarge());

        RuleFor(command => command.ContentLengthBytes)
            .GreaterThanOrEqualTo(ImageSizeBytes.MinBytes)
            .WithDomainError(CatalogApplicationErrors.InvalidImageStream());
    }
}
