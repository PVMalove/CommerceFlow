using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Persistence.Postgres.Outbox;

/// <summary>
/// Фабрика операций PostgreSQL для Transactional Outbox с поддержкой <see cref="ILeasedOutbox"/>:
/// короткий захват пакета через <c>FOR UPDATE SKIP LOCKED</c> с <c>lease_id</c> и пакетное сохранение
/// результатов одним SQL-запросом через <c>jsonb_to_recordset</c> без удержания транзакции БД на сетевом I/O.
/// </summary>
/// <param name="dataSource">Пул подключений PostgreSQL, принадлежащий вызывающей стороне.</param>
public sealed class PostgresOutboxFactory(NpgsqlDataSource dataSource) : IOutboxTransactionFactory, ILeasedOutbox
{
    private const string ClaimLeasedSql = """
                                          WITH pending AS (
                                              SELECT id FROM outbox_messages
                                              WHERE published_at IS NULL AND COALESCE(next_attempt_at, occurred_at) <= @now
                                              ORDER BY COALESCE(next_attempt_at, occurred_at), id
                                              LIMIT @limit FOR UPDATE SKIP LOCKED
                                          ), claimed AS (
                                              UPDATE outbox_messages AS message
                                              SET lease_id = @lease, next_attempt_at = @until
                                              FROM pending
                                              WHERE message.id = pending.id
                                              RETURNING message.id, message.aggregate_type, message.aggregate_id, message.event_type,
                                                        message.payload, message.occurred_at, message.attempts, message.trace_context
                                          )
                                          SELECT * FROM claimed ORDER BY id;
                                          """;

    private const string CompleteLeasedSql = """
                                             UPDATE outbox_messages AS message
                                             SET published_at = outcome.published_at,
                                                 attempts = outcome.attempts,
                                                 next_attempt_at = outcome.next_attempt_at,
                                                 lease_id = NULL
                                             FROM jsonb_to_recordset(@outcomes) AS outcome(
                                                 id bigint,
                                                 published_at timestamptz,
                                                 attempts integer,
                                                 next_attempt_at timestamptz)
                                             WHERE message.id = outcome.id
                                               AND message.lease_id = @lease
                                               AND message.published_at IS NULL;
                                             """;

    /// <inheritdoc />
    public async Task<IReadOnlyList<OutboxMessage>> ClaimAsync(
        int limit,
        DateTimeOffset now,
        Guid leaseId,
        DateTimeOffset leaseUntil,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        await using var command = dataSource.CreateCommand(ClaimLeasedSql);
        command.Parameters.AddWithValue("limit", limit);
        command.Parameters.AddWithValue("now", now.ToUniversalTime());
        command.Parameters.AddWithValue("lease", leaseId);
        command.Parameters.AddWithValue("until", leaseUntil.ToUniversalTime());

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var messages = new List<OutboxMessage>(limit);
        while (await reader.ReadAsync(cancellationToken))
        {
            var payload = JsonSerializer.Deserialize<Dictionary<string, object?>>(reader.GetString(4))
                          ?? throw new InvalidDataException("Outbox payload must be an object");
            messages.Add(new OutboxMessage(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetGuid(2),
                reader.GetString(3),
                payload,
                reader.GetFieldValue<DateTimeOffset>(5),
                PublishedAt: null,
                Attempts: reader.GetInt32(6),
                NextAttemptAt: null,
                TraceContext: reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return messages;
    }

    /// <inheritdoc />
    public async Task CompleteAsync(
        Guid leaseId,
        IReadOnlyList<OutboxMessage> messages,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Count == 0)
        {
            return;
        }

        var json = JsonSerializer.Serialize(messages.Select(message => new
        {
            id = message.Id,
            published_at = message.PublishedAt,
            attempts = message.Attempts,
            next_attempt_at = message.NextAttemptAt
        }));

        await using var command = dataSource.CreateCommand(CompleteLeasedSql);
        command.Parameters.AddWithValue("lease", leaseId);
        command.Parameters.AddWithValue("outcomes", NpgsqlDbType.Jsonb, json);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Открывает транзакцию; освобождение без фиксации отменяет её изменения.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — новая транзакция, которую требуется явно зафиксировать либо освободить для отмены.</returns>
    public async Task<IOutboxTransaction> BeginAsync(CancellationToken cancellationToken)
    {
        var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        try
        {
            return new PostgresOutboxTransaction(connection, await connection.BeginTransactionAsync(cancellationToken));
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}
