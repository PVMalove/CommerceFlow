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
    public async Task<IReadOnlyList<ProductAuditEntry>> GetByProductAsync(
        Guid productId,
        CancellationToken cancellationToken = default)
    {
        var entries = new List<ProductAuditEntry>();
        var rows = context.Audit.AsNoTracking()
            .Where(row => row.ProductId == productId)
            .OrderByDescending(row => row.CreatedAt)
            .ThenByDescending(row => row.Id);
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
