using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Catalog.Infrastructure.Persistence.Models;
using ProductsFlow.Persistence.Postgres.EntityFramework;

namespace ProductsFlow.Catalog.Infrastructure.Repositories;

/// <summary>
/// Дедуплицирует события Identity через EF Core без отдельной фиксации транзакции (Transactional Inbox)
/// с предкомпилированным чтением (<c>EF.CompileAsyncQuery</c>).
/// </summary>
/// <param name="context">Контекст текущего unit of work.</param>
/// <param name="clock">Часы записи времени обработки.</param>
public sealed class PostgresProcessedIdentityEventRepository(CatalogDbContext context, TimeProvider clock)
    : IProcessedIdentityEventRepository
{
    private static readonly Func<CatalogDbContext, long, CancellationToken, Task<ProcessedIdentityEventRow?>>
        GetByMessageIdCompiled = EF.CompileAsyncQuery(
            (CatalogDbContext db, long messageId, CancellationToken _) =>
                db.ProcessedIdentityEvents.AsNoTracking().SingleOrDefault(row => row.MessageId == messageId));

    /// <inheritdoc />
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="messageId"/> неположителен.</exception>
    public Task<bool> TryClaimAsync(
        long messageId,
        string eventType,
        string? traceContext,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(messageId);
        return PostgresInsert.TryAddAsync(
            context,
            new ProcessedIdentityEventRow
            {
                MessageId = messageId,
                EventType = eventType,
                TraceContext = traceContext,
                ProcessedAt = clock.GetUtcNow()
            },
            "processed_messages_pkey",
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ProcessedIdentityEvent?> GetAsync(long messageId, CancellationToken cancellationToken = default)
    {
        var row = await GetByMessageIdCompiled(context, messageId, cancellationToken);
        return row is null
            ? null
            : new ProcessedIdentityEvent(row.MessageId, row.EventType, row.ProcessedAt, row.TraceContext);
    }
}
