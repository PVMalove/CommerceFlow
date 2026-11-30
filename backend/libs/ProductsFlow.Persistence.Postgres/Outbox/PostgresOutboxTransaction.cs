using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Persistence.Postgres.Outbox;

internal sealed class PostgresOutboxTransaction(NpgsqlConnection connection, NpgsqlTransaction transaction)
    : IOutboxTransaction
{
    private const string ClaimSql = """
                                    SELECT id, aggregate_type, aggregate_id, event_type, payload,
                                           occurred_at, published_at, attempts, next_attempt_at, trace_context
                                    FROM outbox_messages
                                    WHERE published_at IS NULL AND (next_attempt_at IS NULL OR next_attempt_at <= @now)
                                    ORDER BY id
                                    LIMIT @limit
                                    FOR UPDATE SKIP LOCKED;
                                    """;

    private const string UpdateSingleSql = """
                                           UPDATE outbox_messages
                                           SET published_at = @published_at,
                                               attempts = @attempts,
                                               next_attempt_at = @next_attempt_at
                                           WHERE id = @id;
                                           """;

    private const string UpdateBatchSql = """
                                          UPDATE outbox_messages AS message
                                          SET published_at = outcome.published_at,
                                              attempts = outcome.attempts,
                                              next_attempt_at = outcome.next_attempt_at
                                          FROM jsonb_to_recordset(@outcomes) AS outcome(
                                              id bigint,
                                              published_at timestamptz,
                                              attempts integer,
                                              next_attempt_at timestamptz)
                                          WHERE message.id = outcome.id;
                                          """;

    /// <summary>
    /// Блокирует готовые к отправке записи outbox, пропуская записи других обработчиков.
    /// </summary>
    public async Task<IReadOnlyList<OutboxMessage>> ClaimUnpublishedAsync(int limit, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(ClaimSql, connection, transaction);
        command.Parameters.AddWithValue("now", now.ToUniversalTime());
        command.Parameters.AddWithValue("limit", limit);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var pending = new List<OutboxMessage>(limit);
        while (await reader.ReadAsync(cancellationToken))
        {
            var payload = JsonSerializer.Deserialize<Dictionary<string, object?>>(reader.GetString(4))
                          ?? throw new InvalidDataException("Outbox payload must be an object");
            pending.Add(new OutboxMessage(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetGuid(2),
                reader.GetString(3),
                payload,
                reader.GetFieldValue<DateTimeOffset>(5),
                reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
                reader.GetInt32(7),
                reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
                reader.IsDBNull(9) ? null : reader.GetString(9)));
        }

        return pending;
    }

    /// <summary>
    /// Обновляет результат отправки заблокированной записи outbox.
    /// </summary>
    public async Task SaveAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(UpdateSingleSql, connection, transaction);
        command.Parameters.AddWithValue("id", message.Id);
        command.Parameters.AddWithValue("published_at", (object?)message.PublishedAt?.ToUniversalTime() ?? DBNull.Value);
        command.Parameters.AddWithValue("attempts", message.Attempts);
        command.Parameters.AddWithValue("next_attempt_at", (object?)message.NextAttemptAt?.ToUniversalTime() ?? DBNull.Value);

        var affected = await command.ExecuteNonQueryAsync(cancellationToken);
        if (affected != 1)
        {
            throw new InvalidOperationException("Outbox row disappeared within the transaction");
        }
    }

    /// <summary>
    /// Пакетно обновляет результаты отправки всех записей одним запросом через <c>jsonb_to_recordset</c>.
    /// </summary>
    public async Task SaveBatchAsync(IReadOnlyList<OutboxMessage> messages, CancellationToken cancellationToken)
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

        await using var command = new NpgsqlCommand(UpdateBatchSql, connection, transaction);
        command.Parameters.AddWithValue("outcomes", NpgsqlDbType.Jsonb, json);
        var affected = await command.ExecuteNonQueryAsync(cancellationToken);
        if (affected != messages.Count)
        {
            throw new InvalidOperationException("Outbox row disappeared within the transaction");
        }
    }

    /// <summary>
    /// Фиксирует изменения текущей транзакции.
    /// </summary>
    public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

    /// <summary>
    /// Освобождает принадлежащие экземпляру ресурсы.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await transaction.DisposeAsync();
        await connection.DisposeAsync();
    }
}
