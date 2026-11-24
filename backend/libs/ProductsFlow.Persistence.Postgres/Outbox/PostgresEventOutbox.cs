using System.Text.Json;
using Npgsql;
using ProductsFlow.Persistence.Postgres.EntityFramework;
using ProductsFlow.Persistence.Postgres.EntityFramework.Models;
using ProductsFlow.Kernel.Domain.Abstractions;

namespace ProductsFlow.Persistence.Postgres.Outbox;

/// <summary>
/// Запись доменных событий в существующую транзакцию PostgreSQL.
/// </summary>
public static class PostgresEventOutbox
{
    // The caller owns the transaction and drains the aggregate; this method never commits.
    /// <summary>
    /// Добавляет доменные события в outbox текущей транзакции без её фиксации.
    /// </summary>
    /// <param name="connection">Открытое подключение; вызывающая сторона управляет его временем жизни.</param>
    /// <param name="transaction">Текущая транзакция; фиксация остаётся обязанностью вызывающей стороны.</param>
    /// <param name="events">События, записываемые в текущую транзакцию outbox.</param>
    /// <param name="traceContext">Контекст трассировки; <c>null</c> означает его отсутствие.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public static async Task AppendAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        IEnumerable<IDomainEvent> events, string? traceContext = null, CancellationToken cancellationToken = default)
    {
        await using var context = await PostgresStorageContext.AttachAsync(connection, transaction, cancellationToken);
        context.Events.AddRange(events.Select(domainEvent => new EventOutboxRow
        {
            AggregateType = domainEvent.AggregateType, AggregateId = domainEvent.AggregateId,
            EventType = domainEvent.EventType, Payload = JsonSerializer.Serialize(domainEvent.ToPayload()),
            OccurredAt = domainEvent.OccurredOnUtc.ToUniversalTime(), TraceContext = traceContext
        }));
        await context.SaveChangesAsync(cancellationToken);
    }
}
