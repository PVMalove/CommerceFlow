using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Models;
using ProductsFlow.Persistence.SqlServer.EntityFramework;

namespace ProductsFlow.Catalog.Persistence.SqlServer.Repositories;

/// <summary>
/// Идемпотентный Transactional Inbox для событий Identity в MS SQL Server (<c>dbo.processed_messages</c>).
/// </summary>
public sealed class SqlServerProcessedIdentityEventRepository(
    CatalogSqlServerDbContext context,
    TimeProvider clock) : IProcessedIdentityEventRepository
{
    /// <inheritdoc />
    public Task<bool> TryClaimAsync(
        long messageId,
        string eventType,
        string? traceContext,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(messageId);

        return SqlServerInsert.TryAddAsync(
            context,
            new SqlServerProcessedIdentityEventRow
            {
                MessageId = messageId,
                EventType = eventType,
                TraceContext = traceContext,
                ProcessedAt = clock.GetUtcNow()
            },
            "PK_processed_messages",
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ProcessedIdentityEvent?> GetAsync(long messageId, CancellationToken cancellationToken = default)
    {
        return await context.ProcessedIdentityEvents
            .AsNoTracking()
            .Where(row => row.MessageId == messageId)
            .Select(row => new ProcessedIdentityEvent(row.MessageId, row.EventType, row.ProcessedAt, row.TraceContext))
            .SingleOrDefaultAsync(cancellationToken);
    }
}
