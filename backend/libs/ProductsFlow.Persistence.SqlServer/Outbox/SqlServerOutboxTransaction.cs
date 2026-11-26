using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Persistence.SqlServer.Outbox;

/// <summary>
/// Транзакция захвата и обновления сообщений Transactional Outbox в MS SQL Server
/// с табличными хинтами <c>WITH (UPDLOCK, READPAST, ROWLOCK)</c> — аналог PostgreSQL <c>FOR UPDATE SKIP LOCKED</c>.
/// Работает напрямую через <see cref="SqlCommand"/> без аллокаций EF Core <c>DbContext</c>.
/// </summary>
internal sealed class SqlServerOutboxTransaction(
    SqlConnection connection,
    SqlTransaction transaction,
    int commandTimeoutSeconds) : IOutboxTransaction
{
    private const string ClaimSql = """
                                    SELECT TOP (@limit)
                                        id,
                                        aggregate_type,
                                        aggregate_id,
                                        event_type,
                                        payload,
                                        occurred_at,
                                        published_at,
                                        attempts,
                                        next_attempt_at,
                                        trace_context
                                    FROM dbo.outbox_messages WITH (UPDLOCK, READPAST, ROWLOCK)
                                    WHERE published_at IS NULL
                                      AND (next_attempt_at IS NULL OR next_attempt_at <= @now)
                                    ORDER BY id ASC;
                                    """;

    private const string SaveSql = """
                                   UPDATE dbo.outbox_messages
                                   SET published_at = @published_at,
                                       attempts = @attempts,
                                       next_attempt_at = @next_attempt_at
                                   WHERE id = @id;
                                   """;

    /// <inheritdoc />
    public async Task<IReadOnlyList<OutboxMessage>> ClaimUnpublishedAsync(
        int limit,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        await using var command = new SqlCommand(ClaimSql, connection, transaction)
        {
            CommandTimeout = commandTimeoutSeconds
        };
        command.Parameters.Add("@limit", SqlDbType.Int).Value = limit;
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = now.ToUniversalTime();

        var claimed = new List<OutboxMessage>(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            claimed.Add(ReadMessage(reader));
        }

        return claimed;
    }

    internal static OutboxMessage ReadMessage(SqlDataReader reader)
    {
        var payloadJson = reader.GetString(4);
        var payload = JsonSerializer.Deserialize<Dictionary<string, object?>>(payloadJson)
                      ?? throw new InvalidDataException("Outbox payload must be a JSON object.");

        return new OutboxMessage(
            Id: reader.GetInt64(0),
            AggregateType: reader.GetString(1),
            AggregateId: reader.GetGuid(2),
            EventType: reader.GetString(3),
            Payload: payload,
            OccurredAt: reader.GetDateTimeOffset(5),
            PublishedAt: reader.IsDBNull(6) ? null : reader.GetDateTimeOffset(6),
            Attempts: reader.GetInt32(7),
            NextAttemptAt: reader.IsDBNull(8) ? null : reader.GetDateTimeOffset(8),
            TraceContext: reader.IsDBNull(9) ? null : reader.GetString(9));
    }

    /// <inheritdoc />
    public async Task SaveAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        await using var command = new SqlCommand(SaveSql, connection, transaction)
        {
            CommandTimeout = commandTimeoutSeconds
        };
        command.Parameters.Add("@id", SqlDbType.BigInt).Value = message.Id;
        command.Parameters.Add("@published_at", SqlDbType.DateTimeOffset).Value =
            message.PublishedAt.HasValue ? message.PublishedAt.Value.ToUniversalTime() : DBNull.Value;
        command.Parameters.Add("@attempts", SqlDbType.Int).Value = message.Attempts;
        command.Parameters.Add("@next_attempt_at", SqlDbType.DateTimeOffset).Value =
            message.NextAttemptAt.HasValue ? message.NextAttemptAt.Value.ToUniversalTime() : DBNull.Value;

        var affected = await command.ExecuteNonQueryAsync(cancellationToken);
        if (affected != 1)
        {
            throw new InvalidOperationException("Outbox row disappeared within the SQL Server transaction.");
        }
    }

    /// <inheritdoc />
    public Task CommitAsync(CancellationToken cancellationToken)
    {
        return transaction.CommitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await transaction.DisposeAsync();
        await connection.DisposeAsync();
    }
}
