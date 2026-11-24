using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Application.Images;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Application.Products.Queries;

/// <summary>
/// Проверяет курсоры и возвращает публичную витрину через транзакционную границу Catalog
/// с опциональным батчевым обогащением подписанными URL изображений.
/// </summary>
/// <param name="transactions">Фабрика транзакций чтения.</param>
/// <param name="cursors">Кодек проверяемых курсоров.</param>
/// <param name="mapper">Преобразование снимка в карточку.</param>
/// <param name="imageUrlAttacher">Опциональный батчевый обогатитель подписанных URL изображений (подключается при наличии S3/MinIO).</param>
public sealed class ListProductsQueryHandler(
    ICatalogUnitOfWorkFactory transactions,
    ICatalogCursorCodec cursors,
    ProductViewMapper mapper,
    ProductImageUrlAttacher? imageUrlAttacher = null) : IQueryHandler<ListProductsQuery, Page<ProductView>>
{
    /// <inheritdoc />
    public async Task<Result<Page<ProductView>, DomainError>> Handle(
        ListProductsQuery query,
        CancellationToken cancellationToken)
    {
        if (query.After is not null && query.Before is not null)
        {
            return Result.Failure<Page<ProductView>, DomainError>(CatalogApplicationErrors.ListCursorConflict());
        }

        CatalogListCursor? after = null;
        CatalogListCursor? before = null;
        if (query.After is not null || query.Before is not null)
        {
            var decoded = cursors.Decode(query.After ?? query.Before, query.Sort);
            if (decoded.IsFailure)
            {
                return Result.Failure<Page<ProductView>, DomainError>(CatalogApplicationErrors.InvalidListCursor());
            }

            if (query.After is not null)
            {
                after = decoded.Value;
            }
            else
            {
                before = decoded.Value;
            }
        }

        ProductPage page;
        ProductView[] views;
        await using (var unit = await transactions.BeginAsync(cancellationToken: cancellationToken))
        {
            page = await unit.Products.ListAsync(
                query.Limit,
                after,
                before,
                query.Category,
                query.MinPrice,
                query.MaxPrice,
                query.Sort,
                cancellationToken);

            views = new ProductView[page.Items.Count];
            for (var index = 0; index < page.Items.Count; index++)
            {
                views[index] = mapper.Map(page.Items[index]);
            }

            if (imageUrlAttacher is not null && views.Length > 0)
            {
                var enriched = await imageUrlAttacher.AttachAsync(views, unit.Products, cancellationToken);
                return Result.Success<Page<ProductView>, DomainError>(new Page<ProductView>(enriched, page.PageInfo));
            }
        }

        return Result.Success<Page<ProductView>, DomainError>(new Page<ProductView>(views, page.PageInfo));
    }
}
