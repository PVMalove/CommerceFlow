using CSharpFunctionalExtensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Application.Images;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Services;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.ReadModels.Queries;

/// <summary>
/// Читает готовую сборную карточку товара (данные Catalog + Identity + Inventory + Order) одним запросом
/// из выделенной PostgreSQL Read-Model БД, избегая синхронных HTTP-обращений к смежным микросервисам.
/// </summary>
/// <param name="cardReader">Узкий интерфейс чтения PostgreSQL Read-Model БД.</param>
/// <param name="visibilityPolicy">Доменная политика видимости карточки.</param>
/// <param name="authorizer">Проверка прав администратора (вызывается только для скрытых карточек при наличии токена).</param>
/// <param name="urlBuilder">Опциональный генератор подписанных URL (<see cref="ValueTask{TResult}"/>).</param>
/// <param name="storageOptionsMonitor">Опциональная конфигурация бакета изображений.</param>
/// <param name="tenant">Tenant запроса.</param>
public sealed class GetProductCardQueryHandler(
    ICatalogProductCardReader cardReader,
    ProductVisibilityPolicy visibilityPolicy,
    ProductAuthorizer authorizer,
    IProductImageUrlBuilder? urlBuilder = null,
    IOptionsMonitor<ProductImageStorageOptions>? storageOptionsMonitor = null,
    CatalogRequestTenant? tenant = null)
    : IQueryHandler<GetProductCardQuery, CatalogProductCardView>
{
    /// <inheritdoc />
    public async Task<Result<CatalogProductCardView, DomainError>> Handle(
        GetProductCardQuery query,
        CancellationToken cancellationToken)
    {
        var productId = ProductId.Create(query.ProductId);
        if (productId.IsFailure)
        {
            return Result.Failure<CatalogProductCardView, DomainError>(CatalogApplicationErrors.ProductNotFound());
        }

        var record = tenant is null
            ? await cardReader.GetByIdAsync(productId.Value, cancellationToken)
            : await cardReader.GetByIdInTenantAsync(tenant.Id, productId.Value, cancellationToken);
        if (record is null || record.Status == ProductStatus.Deleted)
        {
            return Result.Failure<CatalogProductCardView, DomainError>(CatalogApplicationErrors.ProductNotFound());
        }

        var ownerId = OwnerId.Create(record.OwnerId);
        var name = ProductName.Create(record.Name);
        var price = ProductPrice.Create(record.Price);
        var category = ProductCategory.Create(record.Category);
        var revision = SearchRevision.Create(record.CatalogSearchRevision);
        if (ownerId.IsFailure || name.IsFailure || price.IsFailure || category.IsFailure || revision.IsFailure)
        {
            throw new InvalidDataException($"Read-model card '{record.ProductId}' contains corrupt domain fields.");
        }

        var state = new ProductState(
            productId.Value,
            name.Value,
            record.Description,
            price.Value,
            category.Value,
            ownerId.Value,
            record.Status,
            revision.Value,
            record.CreatedAtUtc);

        OwnerId? actorOwnerId = null;
        if (query.Actor is not null && OwnerId.Create(query.Actor.Id) is { IsSuccess: true } parsedActor)
        {
            actorOwnerId = parsedActor.Value;
        }

        var viewer = new Viewer(actorOwnerId, IsAdmin: false);
        var isVisible = visibilityPolicy.IsVisibleInCatalog(state, viewer, record.OwnerIsActive);
        if (!isVisible && query.Actor is not null)
        {
            var admin = await authorizer.IsAdminAsync(query.Actor, cancellationToken);
            if (admin.IsFailure)
            {
                return Result.Failure<CatalogProductCardView, DomainError>(admin.Error);
            }

            isVisible = admin.Value
                        && visibilityPolicy.IsVisibleInCatalog(
                            state,
                            new Viewer(actorOwnerId, IsAdmin: true),
                            record.OwnerIsActive);
        }

        if (!isVisible)
        {
            return Result.Failure<CatalogProductCardView, DomainError>(CatalogApplicationErrors.ProductNotFound());
        }

        string? imageUrl = null;
        if (record.ImageS3Key is not null && urlBuilder is not null && storageOptionsMonitor is not null)
        {
            var options = storageOptionsMonitor.CurrentValue;
            imageUrl = await urlBuilder.BuildPresignedUrlAsync(
                options.BucketName,
                record.ImageS3Key,
                options.PresignedUrlExpiry,
                cancellationToken);
        }

        return Result.Success<CatalogProductCardView, DomainError>(
            CatalogProductCardView.FromRecord(record, imageUrl));
    }
}
