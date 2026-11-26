using ProductsFlow.Catalog.Domain.Specifications;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Images.Commands;

/// <summary>
/// Удаляет метаданные изображения из БД (с записью в аудит) и удаляет объект из S3/MinIO,
/// сохраняя общие <c>seed/</c>-объекты и не удерживая транзакцию БД поверх сетевых вызовов.
/// </summary>
/// <param name="transactions">Фабрика транзакций Catalog.</param>
/// <param name="authorizer">Проверка прав владельца или активного администратора.</param>
/// <param name="storage">Хранилище объектов S3/MinIO.</param>
/// <param name="storageOptionsMonitor">Горячая конфигурация бакета и префикса seed-объектов.</param>
public sealed class DeleteProductImageCommandHandler(
    ICatalogUnitOfWorkFactory transactions,
    ProductAuthorizer authorizer,
    IProductImageStorage storage,
    IOptionsMonitor<ProductImageStorageOptions> storageOptionsMonitor) : ICommandHandler<DeleteProductImageCommand>
{
    /// <inheritdoc />
    public async Task<UnitResult<DomainError>> Handle(
        DeleteProductImageCommand command,
        CancellationToken cancellationToken)
    {
        var productId = ProductId.Create(command.ProductId);
        if (productId.IsFailure)
        {
            return UnitResult.Failure(CatalogApplicationErrors.ProductNotFound());
        }

        var actorOwnerId = OwnerId.Create(command.Actor.Id);
        if (actorOwnerId.IsFailure)
        {
            return UnitResult.Failure(CatalogApplicationErrors.ProductAccessDenied());
        }

        OwnerId ownerId;
        OwnerSnapshot? writer;
        await using (var readUnit = await transactions.BeginAsync(cancellationToken: cancellationToken))
        {
            var product = await readUnit.Products.GetSnapshotAsync(productId.Value, cancellationToken);
            if (product is null)
            {
                return UnitResult.Failure(CatalogApplicationErrors.ProductNotFound());
            }

            ownerId = product.OwnerId;
            writer = await readUnit.Owners.GetAsync(command.Actor.Id, cancellationToken);
        }

        var hydrated = await authorizer.HydrateWriterAsync(command.Actor, ownerId.Value, writer, cancellationToken);
        if (hydrated.IsFailure)
        {
            return UnitResult.Failure(hydrated.Error);
        }

        string s3Key;
        await using (var writeUnit = await transactions.BeginAsync(
                         actorUserId: command.Actor.Id,
                         cancellationToken: cancellationToken))
        {
            var access = await authorizer.RequireActiveWriterAsync(
                writeUnit.Owners, command.Actor, ownerId.Value, hydrated.Value, cancellationToken);
            if (access.IsFailure)
            {
                return UnitResult.Failure(access.Error);
            }

            var product = await writeUnit.Products.GetByIdAsync(productId.Value, forUpdate: true, cancellationToken);
            if (product is null)
            {
                return UnitResult.Failure(CatalogApplicationErrors.ProductNotFound());
            }

            var existingImage = await writeUnit.Products.GetProductImageAsync(productId.Value, cancellationToken);
            if (existingImage is null)
            {
                return UnitResult.Failure(CatalogApplicationErrors.ProductImageNotFound());
            }

            s3Key = existingImage.S3Key;
            await writeUnit.Products.DeleteProductImageAsync(productId.Value, actorOwnerId.Value, cancellationToken);
            await writeUnit.CommitAsync(cancellationToken);
        }

        var options = storageOptionsMonitor.CurrentValue;
        if (!s3Key.StartsWith(options.SeedKeyPrefix, StringComparison.Ordinal))
        {
            await storage.DeleteObjectAsync(options.BucketName, s3Key, cancellationToken);
        }

        return UnitResult.Success<DomainError>();
    }
}
