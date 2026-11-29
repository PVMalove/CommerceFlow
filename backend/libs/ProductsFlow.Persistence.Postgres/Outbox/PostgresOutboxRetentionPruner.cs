using Npgsql;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Persistence.Postgres.Outbox;

/// <summary>
/// Lock-free батчевая очистка опубликованных строк таблицы <c>outbox_messages</c> в PostgreSQL
/// с использованием CTE и <c>FOR UPDATE SKIP LOCKED</c> (не конфликтует с параллельными воркерами и репликами).
/// </summary>
public sealed class PostgresOutboxRetentionPruner : IOutboxRetentionPruner
{
    private const string PruneSql = """
                                    WITH victims AS (
                                        SELECT id
                                        FROM outbox_messages
                                        WHERE published_at IS NOT NULL
                                          AND published_at < @olderThan
                                        ORDER BY id
                                        LIMIT @batchSize
                                        FOR UPDATE SKIP LOCKED
                                    )
                                    DELETE FROM outbox_messages target
                                    USING victims
                                    WHERE target.id = victims.id;
                                    """;

    private readonly Func<CancellationToken, ValueTask<NpgsqlConnection>> openConnection;

    /// <summary>
    /// Создаёт очиститель <c>outbox_messages</c> поверх пула <see cref="NpgsqlDataSource"/>.
    /// </summary>
    /// <param name="dataSource">Пул подключений primary PostgreSQL.</param>
    /// <param name="targetName">Логическое имя таблицы/сервиса для метрик.</param>
    public PostgresOutboxRetentionPruner(NpgsqlDataSource dataSource, string targetName = "postgres.outbox_messages")
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetName);

        this.openConnection = cancellationToken => dataSource.OpenConnectionAsync(cancellationToken);
        TargetName = targetName;
    }

    /// <summary>
    /// Создаёт очиститель <c>outbox_messages</c> поверх пользовательской фабрики соединений (например, со схемой <c>support</c>).
    /// </summary>
    /// <param name="openConnection">Фабрика открытых подключений PostgreSQL.</param>
    /// <param name="targetName">Логическое имя таблицы/сервиса для метрик.</param>
    public PostgresOutboxRetentionPruner(
        Func<CancellationToken, ValueTask<NpgsqlConnection>> openConnection,
        string targetName = "postgres.outbox_messages")
    {
        this.openConnection = openConnection ?? throw new ArgumentNullException(nameof(openConnection));
        ArgumentException.ThrowIfNullOrWhiteSpace(targetName);
        TargetName = targetName;
    }

    /// <inheritdoc />
    public string TargetName { get; }

    /// <inheritdoc />
    public async Task<int> PruneAsync(
        DateTimeOffset olderThanUtc,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        await using var connection = await this.openConnection(cancellationToken);
        await using var command = new NpgsqlCommand(PruneSql, connection);
        command.Parameters.AddWithValue("olderThan", olderThanUtc.ToUniversalTime());
        command.Parameters.AddWithValue("batchSize", batchSize);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
