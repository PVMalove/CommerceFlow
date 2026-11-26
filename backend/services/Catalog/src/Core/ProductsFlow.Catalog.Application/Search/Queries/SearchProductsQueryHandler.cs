using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Application.Images;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Application.Search.Queries;

/// <summary>
/// Выполняет публичный поиск товаров через узкие интерфейсы чтения (ISP: <see cref="IProductSearchReader"/> и <see cref="IProductImageReader"/> —
/// обработчик физически не видит методов записи агрегата).
/// Подписанные URL изображений строятся поверх результата поиска, чтобы не кэшировать истекающие S3-ссылки в Redis.
/// </summary>
/// <param name="searchReader">Узкий интерфейс чтения поискового индекса.</param>
/// <param name="cursorCodec">Кодек курсоров <c>search_after</c>.</param>
/// <param name="imageReader">Узкий интерфейс пакетного чтения метаданных изображений (ISP).</param>
/// <param name="imageUrlAttacher">Батчевый обогатитель подписанных URL через <see cref="ValueTask{TResult}"/>.</param>
/// <param name="tenant">Tenant запроса.</param>
/// <param name="transactions">Фабрика tenant-транзакций для чтения изображений.</param>
public sealed class SearchProductsQueryHandler(
    IProductSearchReader searchReader,
    ISearchCursorCodec cursorCodec,
    IProductImageReader imageReader,
    ProductImageUrlAttacher imageUrlAttacher,
    CatalogRequestTenant? tenant = null,
    ICatalogUnitOfWorkFactory? transactions = null) : IQueryHandler<SearchProductsQuery, Page<ProductView>>
{
    /// <inheritdoc />
    public async Task<Result<Page<ProductView>, DomainError>> Handle(
        SearchProductsQuery query,
        CancellationToken cancellationToken)
    {
        var sort = SearchCursorCodec.ResolveSort(query.Query, query.Sort);
        SearchCursor? decodedCursor = null;

        if (query.Cursor is not null)
        {
            var decoded = cursorCodec.Decode(query.Cursor, sort);
            if (decoded.IsFailure)
            {
                return Result.Failure<Page<ProductView>, DomainError>(decoded.Error);
            }

            decodedCursor = decoded.Value;
        }

        var criteria = new ProductSearchCriteria(
            query.Query,
            query.Category,
            query.MinPrice,
            query.MaxPrice,
            sort,
            query.Limit,
            decodedCursor) { TenantId = tenant?.Id };

        var page = await searchReader.SearchAsync(criteria, cancellationToken);
        if (page.Items.Count == 0)
        {
            return Result.Success<Page<ProductView>, DomainError>(page);
        }

        if (tenant is not null)
        {
            await using var unit =
                await (transactions ?? throw new InvalidOperationException("Tenant image reader missing."))
                    .BeginAsync(cancellationToken: cancellationToken);
            var scopedItems = await imageUrlAttacher.AttachAsync(page.Items, unit.Products, cancellationToken);
            return Result.Success<Page<ProductView>, DomainError>(new Page<ProductView>(scopedItems, page.PageInfo));
        }

        var items = await imageUrlAttacher.AttachAsync(page.Items, imageReader, cancellationToken);

        return Result.Success<Page<ProductView>, DomainError>(new Page<ProductView>(items, page.PageInfo));
    }
}
