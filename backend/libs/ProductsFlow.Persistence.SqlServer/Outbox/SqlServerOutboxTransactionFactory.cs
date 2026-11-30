using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Persistence.SqlServer.Configuration;

namespace ProductsFlow.Persistence.SqlServer.Outbox;

/// <summary>
/// Фабрика транзакций публикации outbox для MS SQL Server.
/// Открывает пулируемое соединение <see cref="SqlConnection"/> и начинает транзакцию <c>ReadCommitted</c>.
/// </summary>
/// <param name="connectionString">Строка подключения к базе MS SQL Server.</param>
/// <param name="optionsMonitor">Настройки таймаутов MS SQL Server (<see cref="IOptionsMonitor{TOptions}"/>).</param>
public sealed class SqlServerOutboxTransactionFactory(
    string connectionString,
    IOptionsMonitor<SqlServerPersistenceOptions>? optionsMonitor = null) : IOutboxTransactionFactory, ILeasedOutbox
{
    private const string ClaimSql = """
                                    ;WITH pending AS (
                                        SELECT TOP (@limit) *
                                        FROM dbo.outbox_messages WITH (UPDLOCK, READPAST, READCOMMITTEDLOCK)
                                        WHERE published_at IS NULL
                                          AND (next_attempt_at IS NULL OR next_attempt_at <= @now)
                                        ORDER BY next_attempt_at, id
                                    )
                                    UPDATE pending
                                    SET lease_id = @lease_id, next_attempt_at = @lease_until
                                    OUTPUT inserted.id, inserted.aggregate_type, inserted.aggregate_id, inserted.event_type,
                                           inserted.payload, inserted.occurred_at, inserted.published_at, inserted.attempts,
                                           inserted.next_attempt_at, inserted.trace_context;
                                    """;

    private const string CompleteSql = """
                                       UPDATE message
                                       SET published_at = outcome.published_at, attempts = outcome.attempts,
                                           next_attempt_at = outcome.next_attempt_at, lease_id = NULL
                                       FROM dbo.outbox_messages AS message
                                       INNER JOIN OPENJSON(@outcomes) WITH (
                                           id bigint, published_at datetimeoffset, attempts int, next_attempt_at datetimeoffset
                                       ) AS outcome ON outcome.id = message.id
                                       WHERE message.lease_id = @lease_id AND message.published_at IS NULL;
                                       """;

    /// <inheritdoc />
    public async Task<IReadOnlyList<OutboxMessage>> ClaimAsync(
        int limit, DateTimeOffset now, Guid leaseId, DateTimeOffset leaseUntil, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(ClaimSql, connection)
        {
            CommandTimeout = optionsMonitor?.CurrentValue.CommandTimeoutSeconds ?? 30
        };
        command.Parameters.Add("@limit", SqlDbType.Int).Value = limit;
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = now;
        command.Parameters.Add("@lease_id", SqlDbType.UniqueIdentifier).Value = leaseId;
        command.Parameters.Add("@lease_until", SqlDbType.DateTimeOffset).Value = leaseUntil;

        var rows = new List<OutboxMessage>(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(SqlServerOutboxTransaction.ReadMessage(reader));
        }

        return rows;
    }

    /// <inheritdoc />
    public async Task CompleteAsync(Guid leaseId, IReadOnlyList<OutboxMessage> messages,
        CancellationToken cancellationToken)
    {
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
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(CompleteSql, connection)
        {
            CommandTimeout = optionsMonitor?.CurrentValue.CommandTimeoutSeconds ?? 30
        };
        command.Parameters.Add("@lease_id", SqlDbType.UniqueIdentifier).Value = leaseId;
        command.Parameters.Add("@outcomes", SqlDbType.NVarChar, -1).Value = json;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IOutboxTransaction> BeginAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("SQL Server connection string is required.");
        }

        var timeout = optionsMonitor?.CurrentValue.CommandTimeoutSeconds ?? 30;
        var connection = new SqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);
            return new SqlServerOutboxTransaction(connection, transaction, timeout);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}
