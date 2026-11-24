using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Models;

namespace ProductsFlow.Catalog.Persistence.SqlServer.Repositories;

/// <summary>
/// Читатель журнала аудита товаров в MS SQL Server.
/// </summary>
public sealed class SqlServerProductAuditReader(CatalogSqlServerDbContext context) : IProductAuditReader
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
