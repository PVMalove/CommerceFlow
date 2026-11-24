using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Catalog.Persistence.SqlServer.EventSourcing;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Models;
using ProductsFlow.Kernel.Domain.Pagination;

namespace ProductsFlow.Catalog.Persistence.SqlServer.Repositories;

/// <summary>
/// Запрос публичной витрины в MS SQL Server с двунаправленной keyset-пагинацией
/// без PostgreSQL-специфичных кортежей <c>ValueTuple</c> (использует стандартный лексикографический предикат T-SQL
/// <c>(Value &gt; @v) OR (Value = @v AND Id &gt; @id)</c> и <c>AsNoTracking</c>).
/// </summary>
public sealed class SqlServerProductListQuery(
    CatalogSqlServerDbContext context,
    ICatalogCursorCodec cursorCodec) : IProductListQuery
{
    /// <summary>
    /// Строит T-SQL-совместимый EF-запрос витрины без выполнения (удобно для инспекции плана/SQL в тестах).
    /// </summary>
    /// <param name="limit">Размер страницы.</param>
    /// <param name="after">Курсор вперёд либо <c>null</c>.</param>
    /// <param name="before">Курсор назад либо <c>null</c>.</param>
    /// <param name="category">Фильтр категории либо <c>null</c>.</param>
    /// <param name="minPrice">Минимальная цена либо <c>null</c>.</param>
    /// <param name="maxPrice">Максимальная цена либо <c>null</c>.</param>
    /// <param name="sort">Порядок сортировки.</param>
    /// <returns>Запрос <see cref="IQueryable{T}"/> с применёнными фильтрами, курсором и <c>Take(limit + 1)</c>.</returns>
    public IQueryable<SqlServerProductRow> BuildQuery(
        int limit,
        CatalogListCursor? after,
        CatalogListCursor? before,
        string? category,
        decimal? minPrice,
        decimal? maxPrice,
        ProductListSortOption sort)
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

        IQueryable<SqlServerProductRow> query = context.Products
            .AsNoTracking()
            .Where(row => row.IsActive && context.Owners.Any(owner => owner.UserId == row.UserId && owner.IsActive));

        if (category is not null)
        {
            query = query.Where(row => row.Category == category);
        }

        if (minPrice.HasValue)
        {
            var min = minPrice.Value;
            query = query.Where(row => row.Price >= min);
        }

        if (maxPrice.HasValue)
        {
            var max = maxPrice.Value;
            query = query.Where(row => row.Price <= max);
        }

        var descending = sort != ProductListSortOption.PriceAsc;
        var greater = before is not null ? descending : !descending;
        if (cursor is not null)
        {
            query = ApplyLexicographicCursor(query, cursor, greater);
        }

        var queryDescending = before is null ? descending : !descending;
        query = ApplyOrdering(query, sort, queryDescending);
        return query.Take(limit + 1);
    }

    /// <inheritdoc />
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
        var query = BuildQuery(limit, after, before, category, minPrice, maxPrice, sort);
        var rows = await query.ToListAsync(cancellationToken);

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
            items[index] = SqlServerProductProjection.ToState(rows[index]);
        }

        return new ProductPage(
            items,
            new PageInfo(
                hasMore ? Encode(rows[^1], sort) : null,
                hasPrev ? Encode(rows[0], sort) : null,
                hasMore,
                hasPrev));
    }

    private static IQueryable<SqlServerProductRow> ApplyLexicographicCursor(
        IQueryable<SqlServerProductRow> query,
        CatalogListCursor cursor,
        bool greater)
    {
        var id = cursor.ProductId;
        if (cursor.Sort == ProductListSortOption.Newest)
        {
            var date = cursor.DateValue!.Value;
            return greater
                ? query.Where(row => row.CreatedAt > date || (row.CreatedAt == date && row.Id.CompareTo(id) > 0))
                : query.Where(row => row.CreatedAt < date || (row.CreatedAt == date && row.Id.CompareTo(id) < 0));
        }

        var price = cursor.PriceValue!.Value;
        return greater
            ? query.Where(row => row.Price > price || (row.Price == price && row.Id.CompareTo(id) > 0))
            : query.Where(row => row.Price < price || (row.Price == price && row.Id.CompareTo(id) < 0));
    }

    private static IQueryable<SqlServerProductRow> ApplyOrdering(
        IQueryable<SqlServerProductRow> query,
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

    private string Encode(SqlServerProductRow row, ProductListSortOption sort)
    {
        return cursorCodec.Encode(new CatalogListCursor(
            sort,
            sort == ProductListSortOption.Newest ? row.CreatedAt : null,
            sort == ProductListSortOption.Newest ? null : row.Price,
            row.Id));
    }
}
