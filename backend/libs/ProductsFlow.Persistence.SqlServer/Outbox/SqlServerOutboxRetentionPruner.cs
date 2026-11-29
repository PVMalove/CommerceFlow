using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Persistence.SqlServer.Configuration;

namespace ProductsFlow.Persistence.SqlServer.Outbox;

/// <summary>
/// Lock-free батчевая очистка опубликованных строк таблицы <c>dbo.outbox_messages</c> в MS SQL Server
/// с табличными хинтами <c>WITH (ROWLOCK, READPAST)</c> и ограничением <c>TOP (@batchSize)</c>.
/// </summary>
/// <param name="connectionString">Строка подключения к базе MS SQL Server.</param>
/// <param name="optionsMonitor">Опциональные параметры таймаута MS SQL Server.</param>
public sealed class SqlServerOutboxRetentionPruner(
    string connectionString,
    IOptionsMonitor<SqlServerPersistenceOptions>? optionsMonitor = null) : IOutboxRetentionPruner
{
    private const string PruneSql = """
                                    DELETE TOP (@batchSize)
                                    FROM dbo.outbox_messages WITH (ROWLOCK, READPAST)
                                    WHERE published_at IS NOT NULL
                                      AND published_at < @olderThan;
                                    """;

    /// <inheritdoc />
    public string TargetName => "sqlserver.dbo.outbox_messages";

    /// <inheritdoc />
    public async Task<int> PruneAsync(
        DateTimeOffset olderThanUtc,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("SQL Server connection string is required.");
        }

        var timeout = optionsMonitor?.CurrentValue.CommandTimeoutSeconds ?? 30;
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = new SqlCommand(PruneSql, connection)
        {
            CommandTimeout = timeout
        };
        command.Parameters.Add("@batchSize", SqlDbType.Int).Value = batchSize;
        command.Parameters.Add("@olderThan", SqlDbType.DateTimeOffset).Value = olderThanUtc.ToUniversalTime();
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
