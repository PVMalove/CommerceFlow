using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Persistence.Postgres.Outbox;

namespace ProductsFlow.Identity.Infrastructure.Outbox;

/// <summary>Захватывает outbox Identity короткими PostgreSQL-операциями с истекающей арендой.</summary>
public sealed class IdentityLeasedOutbox(NpgsqlDataSource dataSource) : IOutboxTransactionFactory, ILeasedOutbox
{
    private readonly PostgresOutboxFactory transactions = new(dataSource);

    private const string ClaimSql = """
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

    private const string CompleteSql = """
                                       UPDATE outbox_messages AS message
                                       SET published_at = outcome.published_at, attempts = outcome.attempts,
                                           next_attempt_at = outcome.next_attempt_at, lease_id = NULL
                                       FROM jsonb_to_recordset(@outcomes) AS outcome(
                                           id bigint, published_at timestamptz, attempts integer, next_attempt_at timestamptz)
                                       WHERE message.id = outcome.id AND message.lease_id = @lease AND message.published_at IS NULL;
                                       """;

    /// <inheritdoc />
    public async Task<IReadOnlyList<OutboxMessage>> ClaimAsync(
        int limit, DateTimeOffset now, Guid leaseId, DateTimeOffset leaseUntil, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(ClaimSql);
        command.Parameters.AddWithValue("limit", limit);
        command.Parameters.AddWithValue("now", now.ToUniversalTime());
        command.Parameters.AddWithValue("lease", leaseId);
        command.Parameters.AddWithValue("until", leaseUntil.ToUniversalTime());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var messages = new List<OutboxMessage>(limit);
        while (await reader.ReadAsync(cancellationToken))
        {
            var payload = JsonSerializer.Deserialize<Dictionary<string, object?>>(reader.GetString(4))
                          ?? throw new InvalidDataException("Identity outbox payload must be an object.");
            messages.Add(new OutboxMessage(
                reader.GetInt64(0), reader.GetString(1), reader.GetGuid(2), reader.GetString(3), payload,
                reader.GetFieldValue<DateTimeOffset>(5), Attempts: reader.GetInt32(6),
                TraceContext: reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return messages;
    }

    /// <inheritdoc />
    public async Task CompleteAsync(Guid leaseId, IReadOnlyList<OutboxMessage> messages,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(messages.Select(message => new
        {
            id = message.Id,
            published_at = message.PublishedAt,
            attempts = message.Attempts,
            next_attempt_at = message.NextAttemptAt
        }));
        await using var command = dataSource.CreateCommand(CompleteSql);
        command.Parameters.AddWithValue("lease", leaseId);
        command.Parameters.AddWithValue("outcomes", NpgsqlDbType.Jsonb, json);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task<IOutboxTransaction> BeginAsync(CancellationToken cancellationToken) =>
        this.transactions.BeginAsync(cancellationToken);
}
