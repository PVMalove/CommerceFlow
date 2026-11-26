using ProductsFlow.Catalog.Domain.Specifications;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Domain.Entities;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Images.Commands;

/// <summary>
/// Загружает новое или заменяет существующее изображение товара в S3/MinIO и фиксирует метаданные и аудит в БД.
/// Проверка Identity и загрузка бинарного потока в S3 выполняются ВНЕ транзакции БД.
/// </summary>
/// <param name="transactions">Фабрика транзакций Catalog.</param>
/// <param name="authorizer">Проверка владельца или активного администратора.</param>
/// <param name="storage">Хранилище объектов S3/MinIO.</param>
/// <param name="storageOptionsMonitor">Горячая конфигурация бакета и префикса seed-объектов.</param>
/// <param name="clock">Часы операции.</param>
public sealed class UpsertProductImageCommandHandler(
    ICatalogUnitOfWorkFactory transactions,
    ProductAuthorizer authorizer,
    IProductImageStorage storage,
    IOptionsMonitor<ProductImageStorageOptions> storageOptionsMonitor,
    TimeProvider clock) : ICommandHandler<UpsertProductImageCommand, ProductImageMutationView>
{
    /// <inheritdoc />
    public async Task<Result<ProductImageMutationView, DomainError>> Handle(
        UpsertProductImageCommand command,
        CancellationToken cancellationToken)
    {
        var productId = ProductId.Create(command.ProductId);
        if (productId.IsFailure)
        {
            return Result.Failure<ProductImageMutationView, DomainError>(CatalogApplicationErrors.ProductNotFound());
        }

        var actorOwnerId = OwnerId.Create(command.Actor.Id);
        if (actorOwnerId.IsFailure)
        {
            return Result.Failure<ProductImageMutationView, DomainError>(CatalogApplicationErrors
                .ProductAccessDenied());
        }

        var contentType = ImageContentType.Create(command.ContentType);
        if (contentType.IsFailure)
        {
            return Result.Failure<ProductImageMutationView, DomainError>(
                CatalogApplicationErrors.UnsupportedImageMediaType());
        }

        if (command.ContentLengthBytes > ImageSizeBytes.MaxBytes)
        {
            return Result.Failure<ProductImageMutationView, DomainError>(CatalogApplicationErrors.ImageTooLarge());
        }

        var sizeBytes = ImageSizeBytes.Create((int)command.ContentLengthBytes);
        if (sizeBytes.IsFailure)
        {
            return Result.Failure<ProductImageMutationView, DomainError>(CatalogApplicationErrors.InvalidImageStream());
        }

        OwnerId ownerId;
        OwnerSnapshot? writer;
        ProductImage? existingImage;
        await using (var readUnit = await transactions.BeginAsync(cancellationToken: cancellationToken))
        {
            var product = await readUnit.Products.GetSnapshotAsync(productId.Value, cancellationToken);
            if (product is null)
            {
                return Result.Failure<ProductImageMutationView, DomainError>(CatalogApplicationErrors
                    .ProductNotFound());
            }

            ownerId = product.OwnerId;
            writer = await readUnit.Owners.GetAsync(command.Actor.Id, cancellationToken);
        }

        var hydrated = await authorizer.HydrateWriterAsync(command.Actor, ownerId.Value, writer, cancellationToken);
        if (hydrated.IsFailure)
        {
            return Result.Failure<ProductImageMutationView, DomainError>(hydrated.Error);
        }

        var options = storageOptionsMonitor.CurrentValue;
        var s3Key = $"products/{productId.Value.Value}/{Guid.NewGuid():N}";

        await storage.PutObjectAsync(
            options.BucketName,
            s3Key,
            command.Content,
            contentType.Value.Name,
            sizeBytes.Value.Value,
            cancellationToken);

        await using (var writeUnit = await transactions.BeginAsync(
                         actorUserId: command.Actor.Id,
                         cancellationToken: cancellationToken))
        {
            var access = await authorizer.RequireActiveWriterAsync(
                writeUnit.Owners, command.Actor, ownerId.Value, hydrated.Value, cancellationToken);
            if (access.IsFailure)
            {
                return Result.Failure<ProductImageMutationView, DomainError>(access.Error);
            }

            var currentProduct = await writeUnit.Products.GetByIdAsync(
                productId.Value,
                forUpdate: true,
                cancellationToken);
            if (currentProduct is null)
            {
                return Result.Failure<ProductImageMutationView, DomainError>(CatalogApplicationErrors
                    .ProductNotFound());
            }

            existingImage = await writeUnit.Products.GetProductImageAsync(productId.Value, cancellationToken);
            var now = clock.GetUtcNow();
            var imageEntity = ProductImage.Create(
                productId.Value,
                s3Key,
                contentType.Value,
                sizeBytes.Value,
                existingImage?.CreatedAtUtc ?? now,
                now);
            if (imageEntity.IsFailure)
            {
                return Result.Failure<ProductImageMutationView, DomainError>(imageEntity.Error);
            }

            await writeUnit.Products.UpsertProductImageAsync(imageEntity.Value, actorOwnerId.Value, cancellationToken);
            await writeUnit.CommitAsync(cancellationToken);
        }

        if (existingImage is not null
            && !string.Equals(existingImage.S3Key, s3Key, StringComparison.Ordinal)
            && !existingImage.S3Key.StartsWith(options.SeedKeyPrefix, StringComparison.Ordinal))
        {
            await storage.DeleteObjectAsync(options.BucketName, existingImage.S3Key, cancellationToken);
        }

        return Result.Success<ProductImageMutationView, DomainError>(
            new ProductImageMutationView(existingImage is not null));
    }
}
