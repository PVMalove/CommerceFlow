using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Catalog.Infrastructure.Persistence.Models;

namespace ProductsFlow.Catalog.Infrastructure.Repositories;

/// <summary>
/// Читает аудит товара потоковым запросом без отслеживания сущностей.
/// </summary>
/// <param name="context">Контекст текущего unit of work.</param>
public sealed class PostgresProductAuditReader(CatalogDbContext context) : IProductAuditReader
{
    /// <inheritdoc />
    public Task<bool> ExistsAsync(Guid productId, CancellationToken cancellationToken = default) =>
        context.Audit.AnyAsync(row => row.ProductId == productId, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<ProductAuditEntry>> GetByProductAsync(
        Guid productId, CancellationToken cancellationToken = default) =>
        ReadAsync(context.Audit.AsNoTracking().Where(row => row.ProductId == productId), null, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<ProductAuditEntry>> GetPageAsync(Guid productId, int limit, long? beforeId,
        CancellationToken cancellationToken = default)
    {
        var query = context.Audit.AsNoTracking().Where(row => row.ProductId == productId);
        if (beforeId is { } id)
        {
            query = from row in query
                from anchor in context.Audit
                where anchor.Id == id && anchor.ProductId == productId
                                      && (row.CreatedAt < anchor.CreatedAt
                                          || (row.CreatedAt == anchor.CreatedAt && row.Id < anchor.Id))
                select row;
        }

        return ReadAsync(query, limit, cancellationToken);
    }

    private static async Task<IReadOnlyList<ProductAuditEntry>> ReadAsync(
        IQueryable<ProductAuditRow> query, int? limit, CancellationToken cancellationToken)
    {
        var entries = new List<ProductAuditEntry>();
        IQueryable<ProductAuditRow>
            rows = query.OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id);
        if (limit.HasValue)
        {
            rows = rows.Take(limit.Value);
        }

        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            entries.Add(new ProductAuditEntry(
                row.Id,
                row.ProductId,
                Guid.TryParse(row.ActorUserId, out var actor) ? actor : null,
                row.Action,
                row.Description,
                row.CreatedAt));
        }

        return entries;
    }
}
