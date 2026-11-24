using CSharpFunctionalExtensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Images;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Application.ReadModels.Queries;

/// <summary>
/// Возвращает страницу обогащённых сборных карточек из выделенной PostgreSQL Read-Model БД за один локальный запрос
/// и подписывает URL изображений через <see cref="ValueTask{TResult}"/> (0 HTTP-вызовов в смежные сервисы и 0 N+1).
/// </summary>
/// <param name="cardReader">Узкий читатель PostgreSQL Read-Model БД.</param>
/// <param name="urlBuilder">Опциональный генератор подписанных URL изображений.</param>
/// <param name="storageOptionsMonitor">Опциональная конфигурация бакета изображений.</param>
/// <param name="tenant">Tenant запроса.</param>
public sealed class ListProductCardsQueryHandler(
    ICatalogProductCardReader cardReader,
    IProductImageUrlBuilder? urlBuilder = null,
    IOptionsMonitor<ProductImageStorageOptions>? storageOptionsMonitor = null,
    CatalogRequestTenant? tenant = null)
    : IQueryHandler<ListProductCardsQuery, Page<CatalogProductCardView>>
{
    /// <inheritdoc />
    public async Task<Result<Page<CatalogProductCardView>, DomainError>> Handle(
        ListProductCardsQuery query,
        CancellationToken cancellationToken)
    {
        var criteria = new ProductCardListCriteria(
            query.Limit,
            query.Category,
            query.MinPrice,
            query.MaxPrice,
            query.OnlyInStock,
            query.Sort,
            query.AfterCursor) { TenantId = tenant?.Id };

        var page = await cardReader.ListAsync(criteria, cancellationToken);
        if (page.Items.Count == 0)
        {
            return Result.Success<Page<CatalogProductCardView>, DomainError>(
                new Page<CatalogProductCardView>(Array.Empty<CatalogProductCardView>(), page.PageInfo));
        }

        var options = storageOptionsMonitor?.CurrentValue;
        var views = new CatalogProductCardView[page.Items.Count];
        for (var index = 0; index < page.Items.Count; index++)
        {
            var record = page.Items[index];
            string? imageUrl = null;
            if (record.ImageS3Key is not null && urlBuilder is not null && options is not null)
            {
                imageUrl = await urlBuilder.BuildPresignedUrlAsync(
                    options.BucketName,
                    record.ImageS3Key,
                    options.PresignedUrlExpiry,
                    cancellationToken);
            }

            views[index] = CatalogProductCardView.FromRecord(record, imageUrl);
        }

        return Result.Success<Page<CatalogProductCardView>, DomainError>(
            new Page<CatalogProductCardView>(views, page.PageInfo));
    }
}
