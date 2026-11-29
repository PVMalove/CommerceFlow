using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Order.Persistence.Postgres;

/// <summary>
/// Lock-free двухступенчатый обслуживающий pruner для таблицы <c>idempotency_keys</c> Order:
/// <list type="number">
/// <item><description>Старше 7 суток (<see cref="OrderIdempotencyRetentionOptions.CompactAfterDays"/>): обнуляет <c>request_fingerprint_v2</c> / <c>fingerprint_key_version</c> и проставляет <c>compacted_at</c>, сохраняя привязку <c>(user_id, key_uuid) → order_id</c> для <c>GET /orders/checkout-result</c>.</description></item>
/// <item><description>Старше 90 суток (<see cref="OrderIdempotencyRetentionOptions.DeleteAfterDays"/>): удаляет устаревшие строки батчами через <c>FOR UPDATE SKIP LOCKED</c>.</description></item>
/// </list>
/// </summary>
public sealed class PostgresOrderIdempotencyRetentionPruner : IOutboxRetentionPruner
{
    internal const string CompactSql = """
                                       WITH victims AS (
                                           SELECT user_id, key
                                           FROM idempotency_keys
                                           WHERE compacted_at IS NULL
                                             AND created_at < @compactCutoff
                                           ORDER BY created_at, user_id, key
                                           LIMIT @batchSize
                                           FOR UPDATE SKIP LOCKED
                                       )
                                       UPDATE idempotency_keys target
                                       SET request_fingerprint_v2 = NULL,
                                           fingerprint_key_version = NULL,
                                           compacted_at = @nowUtc
                                       FROM victims
                                       WHERE target.user_id = victims.user_id
                                         AND target.key = victims.key;
                                       """;

    internal const string DeleteSql = """
                                      WITH victims AS (
                                          SELECT user_id, key
                                          FROM idempotency_keys
                                          WHERE created_at < @deleteCutoff
                                          ORDER BY created_at, user_id, key
                                          LIMIT @batchSize
                                          FOR UPDATE SKIP LOCKED
                                      )
                                      DELETE FROM idempotency_keys target
                                      USING victims
                                      WHERE target.user_id = victims.user_id
                                        AND target.key = victims.key;
                                      """;

    private readonly NpgsqlDataSource dataSource;
    private readonly IOptionsMonitor<OrderIdempotencyRetentionOptions> optionsMonitor;
    private readonly TimeProvider clock;

    /// <summary>
    /// Создаёт двухступенчатый pruner таблицы <c>idempotency_keys</c> поверх пула primary PostgreSQL.
    /// </summary>
    public PostgresOrderIdempotencyRetentionPruner(
        NpgsqlDataSource dataSource,
        IOptionsMonitor<OrderIdempotencyRetentionOptions> optionsMonitor,
        TimeProvider clock)
    {
        this.dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        this.optionsMonitor = optionsMonitor ?? throw new ArgumentNullException(nameof(optionsMonitor));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <inheritdoc />
    public string TargetName => "order.idempotency_keys";

    /// <inheritdoc />
    public async Task<int> PruneAsync(
        DateTimeOffset olderThanUtc,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        var options = optionsMonitor.CurrentValue;
        var nowUtc = clock.GetUtcNow().ToUniversalTime();
        var compactCutoff = nowUtc - TimeSpan.FromDays(Math.Max(1, options.CompactAfterDays));
        var deleteDays = Math.Max(options.CompactAfterDays + 1, options.DeleteAfterDays);
        var deleteCutoff = nowUtc - TimeSpan.FromDays(deleteDays);

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);

        var compacted = await CompactBatchAsync(connection, compactCutoff, nowUtc, batchSize, cancellationToken);
        var remaining = batchSize - compacted;
        var deleted = remaining > 0
            ? await DeleteExpiredBatchAsync(connection, deleteCutoff, remaining, cancellationToken)
            : 0;

        return compacted + deleted;
    }

    /// <summary>
    /// Выполняет один lock-free батч компактизации записей старше <paramref name="compactCutoffUtc"/>.
    /// </summary>
    public static async Task<int> CompactBatchAsync(
        NpgsqlConnection connection,
        DateTimeOffset compactCutoffUtc,
        DateTimeOffset nowUtc,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        await using var command = new NpgsqlCommand(CompactSql, connection);
        command.Parameters.AddWithValue("compactCutoff", compactCutoffUtc.ToUniversalTime());
        command.Parameters.AddWithValue("nowUtc", nowUtc.ToUniversalTime());
        command.Parameters.AddWithValue("batchSize", batchSize);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Выполняет один lock-free батч удаления записей старше <paramref name="deleteCutoffUtc"/>.
    /// </summary>
    public static async Task<int> DeleteExpiredBatchAsync(
        NpgsqlConnection connection,
        DateTimeOffset deleteCutoffUtc,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        await using var command = new NpgsqlCommand(DeleteSql, connection);
        command.Parameters.AddWithValue("deleteCutoff", deleteCutoffUtc.ToUniversalTime());
        command.Parameters.AddWithValue("batchSize", batchSize);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
