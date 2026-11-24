using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Kernel.Domain.Abstractions;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Persistence.SqlServer.EntityFramework.Models;

namespace ProductsFlow.Persistence.SqlServer.Outbox;

/// <summary>
/// Записывает интеграционные события в таблицу <c>dbo.outbox_messages</c> внутри текущей бизнес-транзакции EF Core
/// без самостоятельной фиксации (<c>Commit</c> остаётся за Unit of Work).
/// </summary>
/// <typeparam name="TContext">Контекст сервиса с подключённой конфигурацией <see cref="SqlServerEventOutboxRow"/>.</typeparam>
/// <param name="context">Контекст текущей транзакции.</param>
public sealed class SqlServerTransactionalEventOutbox<TContext>(TContext context) : ITransactionalEventOutbox
    where TContext : DbContext
{
    /// <inheritdoc />
    public async Task AppendAsync(
        IReadOnlyList<IDomainEvent> events,
        string? traceContext = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (events.Count == 0)
        {
            return;
        }

        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Transactional outbox requires an active database transaction.");
        }

        var rows = new SqlServerEventOutboxRow[events.Count];
        for (var index = 0; index < events.Count; index++)
        {
            var domainEvent = events[index];
            rows[index] = new SqlServerEventOutboxRow
            {
                AggregateType = domainEvent.AggregateType,
                AggregateId = domainEvent.AggregateId,
                EventType = domainEvent.EventType,
                Payload = JsonSerializer.Serialize(domainEvent.ToPayload()),
                OccurredAt = domainEvent.OccurredOnUtc.ToUniversalTime(),
                TraceContext = traceContext
            };
        }

        context.Set<SqlServerEventOutboxRow>().AddRange(rows);
        await context.SaveChangesAsync(cancellationToken);

        for (var index = 0; index < rows.Length; index++)
        {
            context.Entry(rows[index]).State = EntityState.Detached;
        }
    }
}
