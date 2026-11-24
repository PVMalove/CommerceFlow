using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Catalog.Infrastructure.EventSourcing;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Catalog.Infrastructure.Persistence.Models;
using ProductsFlow.Kernel.Domain.Pagination;

namespace ProductsFlow.Catalog.Infrastructure.Repositories;

/// <summary>
/// Выбирает публичную витрину с устойчивой сортировкой по значению и UUID товара.
/// </summary>
/// <param name="context">Контекст текущей транзакции.</param>
/// <param name="cursorCodec">Кодек навигационных курсоров.</param>
public sealed class PostgresProductListQuery(CatalogDbContext context, ICatalogCursorCodec cursorCodec)
    : IProductListQuery
{
    /// <inheritdoc />
    /// <exception cref="ArgumentOutOfRangeException">Размер страницы вне допустимого диапазона.</exception>
    /// <exception cref="ArgumentException">Курсор или сортировка некорректны либо переданы оба направления.</exception>
    public async Task<ProductPage> ExecuteAsync(
        int limit,
        CatalogListCursor? after,
        CatalogListCursor? before,
        string? category,
        decimal? minPrice,
        decimal? maxPrice,
        ProductListSortOption sort,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, int.MaxValue - 1);
        if (!Enum.IsDefined(sort) || (after is not null && before is not null))
        {
            throw new ArgumentException("Choose a valid sort and at most one cursor.");
        }

        var cursor = before ?? after;
        if (cursor is not null)
        {
            _ = cursorCodec.Encode(cursor);
            if (cursor.Sort != sort)
            {
                throw new ArgumentException("The cursor sort does not match the query.", nameof(sort));
            }
        }

        IQueryable<ProductRow> query = context.Products.AsNoTracking().Where(row =>
            row.IsActive && context.Owners.Any(owner => owner.UserId == row.UserId && owner.IsActive));
        if (category is not null)
        {
            query = query.Where(row => row.Category == category);
        }

        if (minPrice.HasValue)
        {
            var min = (double)minPrice.Value;
            query = query.Where(row => row.Price >= min);
        }

        if (maxPrice.HasValue)
        {
            var max = (double)maxPrice.Value;
            query = query.Where(row => row.Price <= max);
        }

        var descending = sort != ProductListSortOption.PriceAsc;
        var greater = before is not null ? descending : !descending;
        if (cursor is not null)
        {
            query = ApplyCursor(query, cursor, greater);
        }

        var queryDescending = before is null ? descending : !descending;
        query = ApplyOrdering(query, sort, queryDescending);
        var rows = await query.Take(limit + 1).ToListAsync(cancellationToken);
        var overfetched = rows.Count > limit;
        if (overfetched)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        if (before is not null)
        {
            rows.Reverse();
        }

        if (rows.Count == 0)
        {
            return new ProductPage([], new PageInfo(null, null, false, false));
        }

        var hasMore = before is not null || overfetched;
        var hasPrev = before is not null ? overfetched : after is not null;
        var items = new Domain.Snapshots.ProductState[rows.Count];
        for (var index = 0; index < rows.Count; index++)
        {
            items[index] = ProductProjection.ToState(rows[index]);
        }

        return new ProductPage(
            items,
            new PageInfo(
                hasMore ? Encode(rows[^1], sort) : null,
                hasPrev ? Encode(rows[0], sort) : null,
                hasMore,
                hasPrev));
    }

    private static IQueryable<ProductRow> ApplyCursor(
        IQueryable<ProductRow> query,
        CatalogListCursor cursor,
        bool greater)
    {
        if (cursor.Sort == ProductListSortOption.Newest)
        {
            var date = cursor.DateValue!.Value;
            return greater
                ? query.Where(row => EF.Functions.GreaterThan(
                    ValueTuple.Create(row.CreatedAt, row.Id),
                    ValueTuple.Create(date, cursor.ProductId)))
                : query.Where(row => EF.Functions.LessThan(
                    ValueTuple.Create(row.CreatedAt, row.Id),
                    ValueTuple.Create(date, cursor.ProductId)));
        }

        var price = (double)cursor.PriceValue!.Value;
        return greater
            ? query.Where(row => EF.Functions.GreaterThan(
                ValueTuple.Create(row.Price, row.Id),
                ValueTuple.Create(price, cursor.ProductId)))
            : query.Where(row => EF.Functions.LessThan(
                ValueTuple.Create(row.Price, row.Id),
                ValueTuple.Create(price, cursor.ProductId)));
    }

    private static IQueryable<ProductRow> ApplyOrdering(
        IQueryable<ProductRow> query,
        ProductListSortOption sort,
        bool descending)
    {
        if (sort == ProductListSortOption.Newest)
        {
            return descending
                ? query.OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
                : query.OrderBy(row => row.CreatedAt).ThenBy(row => row.Id);
        }

        return descending
            ? query.OrderByDescending(row => row.Price).ThenByDescending(row => row.Id)
            : query.OrderBy(row => row.Price).ThenBy(row => row.Id);
    }

    private string Encode(ProductRow row, ProductListSortOption sort)
    {
        return cursorCodec.Encode(new CatalogListCursor(
            sort,
            sort == ProductListSortOption.Newest ? row.CreatedAt : null,
            sort == ProductListSortOption.Newest ? null : (decimal)row.Price,
            row.Id));
    }
}
