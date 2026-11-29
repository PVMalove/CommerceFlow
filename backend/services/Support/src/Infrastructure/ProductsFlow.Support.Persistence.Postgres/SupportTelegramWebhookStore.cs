using Npgsql;
using NpgsqlTypes;

namespace ProductsFlow.Support.Persistence.Postgres;

/// <summary>
/// Захваченное входящее обновление Telegram из долговечной PostgreSQL-очереди webhook-ов.
/// </summary>
/// <param name="UpdateId">Монотонный идентификатор обновления Telegram (<c>update_id</c>).</param>
/// <param name="PayloadJson">Исходный JSON-объект обновления Telegram.</param>
/// <param name="LeaseId">Идентификатор текущей аренды строки воркером.</param>
/// <param name="Attempts">Количество предыдущих попыток обработки.</param>
public sealed record ClaimedTelegramWebhookUpdate(
    long UpdateId,
    string PayloadJson,
    Guid LeaseId,
    int Attempts);

/// <summary>
/// Порт долговечной PostgreSQL-очереди входящих Telegram Webhook-обновлений (<c>FOR UPDATE SKIP LOCKED</c>),
/// позволяющий горизонтально масштабировать <c>Host.TelegramWorker</c> (2+ реплики) без конфликтов 409 <c>getUpdates</c>.
/// </summary>
public interface ISupportTelegramWebhookStore
{
    /// <summary>
    /// Идемпотентно ставит обновление Telegram в очередь (дедупликация по <paramref name="updateId"/>).
    /// </summary>
    /// <param name="updateId">Идентификатор обновления Telegram.</param>
    /// <param name="payloadJson">Сырой JSON-конверт обновления.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns><c>true</c>, если обновление добавлено впервые; <c>false</c>, если дубликат уже существует.</returns>
    Task<bool> EnqueueAsync(long updateId, string payloadJson, CancellationToken cancellationToken = default);

    /// <summary>
    /// Атомарно захватывает пакет ожидающих webhook-обновлений для конкурентной обработки несколькими репликами воркера.
    /// </summary>
    /// <param name="batchSize">Максимальное количество обновлений в пакете.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Список захваченных обновлений с выданными арендами.</returns>
    Task<IReadOnlyList<ClaimedTelegramWebhookUpdate>> ClaimBatchAsync(
        int batchSize,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Помечает webhook-обновление успешно обработанным.
    /// </summary>
    /// <param name="updateId">Идентификатор обновления.</param>
    /// <param name="leaseId">Идентификатор аренды воркера.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task MarkProcessedAsync(long updateId, Guid leaseId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Откладывает повторную обработку webhook-обновления после временного сбоя с backoff.
    /// </summary>
    /// <param name="updateId">Идентификатор обновления.</param>
    /// <param name="leaseId">Идентификатор аренды воркера.</param>
    /// <param name="attempts">Обновлённый счётчик попыток.</param>
    /// <param name="nextAvailableAt">Время следующей попытки UTC.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task RescheduleAsync(
        long updateId,
        Guid leaseId,
        int attempts,
        DateTimeOffset nextAvailableAt,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет до <paramref name="batchSize"/> обработанных webhook-обновлений старше <paramref name="olderThanUtc"/>
    /// через <c>FOR UPDATE SKIP LOCKED</c> без блокировки активных записей.
    /// </summary>
    /// <param name="olderThanUtc">Верхняя граница времени обработки (UTC).</param>
    /// <param name="batchSize">Максимальный размер пакета удаления.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Количество удалённых строк.</returns>
    Task<int> PruneProcessedAsync(
        DateTimeOffset olderThanUtc,
        int batchSize,
        CancellationToken cancellationToken = default) => Task.FromResult(0);
}

/// <summary>
/// Реализация <see cref="ISupportTelegramWebhookStore"/> поверх PostgreSQL (<c>support.telegram_webhook_updates</c>)
/// с <c>FOR UPDATE SKIP LOCKED</c> и дедупликацией по <c>update_id</c>.
/// Схема таблицы создаётся и обновляется через EF Core миграции <c>SupportDbContext</c>.
/// </summary>
/// <param name="connections">Фабрика подключений схемы <c>support</c>.</param>
/// <param name="clock">Источник времени UTC.</param>
public sealed class PostgresSupportTelegramWebhookStore(
    ISupportPostgresConnectionFactory connections,
    TimeProvider clock) : ISupportTelegramWebhookStore
{
    private const int MaxAttempts = 5;

    /// <inheritdoc />
    public async Task<bool> EnqueueAsync(long updateId, string payloadJson, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(updateId, 0);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadJson);

        await using var connection = await connections.OpenConnectionAsync(cancellationToken);

        var now = clock.GetUtcNow();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO support.telegram_webhook_updates (update_id, payload, received_at, available_at, attempts)
            VALUES (@updateId, @payload, @now, @now, 0)
            ON CONFLICT (update_id) DO NOTHING
            """,
            connection);
        command.Parameters.AddWithValue("updateId", updateId);
        command.Parameters.Add(new NpgsqlParameter("payload", NpgsqlDbType.Jsonb) { Value = payloadJson });
        command.Parameters.AddWithValue("now", now);

        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ClaimedTelegramWebhookUpdate>> ClaimBatchAsync(
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        await using var connection = await connections.OpenConnectionAsync(cancellationToken);

        var now = clock.GetUtcNow();
        var leaseId = Guid.NewGuid();
        var leaseUntil = now.AddMinutes(2);

        await using var command = new NpgsqlCommand(
            """
            WITH candidates AS (
                SELECT update_id
                FROM support.telegram_webhook_updates
                WHERE processed_at IS NULL
                  AND attempts < @maxAttempts
                  AND available_at <= @now
                ORDER BY update_id
                LIMIT @limit
                FOR UPDATE SKIP LOCKED
            )
            UPDATE support.telegram_webhook_updates target
            SET lease_id = @leaseId,
                available_at = @leaseUntil
            FROM candidates
            WHERE target.update_id = candidates.update_id
            RETURNING target.update_id, target.payload::text, target.lease_id, target.attempts
            """,
            connection);
        command.Parameters.AddWithValue("maxAttempts", MaxAttempts);
        command.Parameters.AddWithValue("now", now);
        command.Parameters.AddWithValue("limit", batchSize);
        command.Parameters.AddWithValue("leaseId", leaseId);
        command.Parameters.AddWithValue("leaseUntil", leaseUntil);

        var result = new List<ClaimedTelegramWebhookUpdate>(batchSize);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new ClaimedTelegramWebhookUpdate(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetGuid(2),
                reader.GetInt32(3)));
        }

        return result;
    }

    /// <inheritdoc />
    public async Task MarkProcessedAsync(long updateId, Guid leaseId, CancellationToken cancellationToken = default)
    {
        await using var connection = await connections.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            UPDATE support.telegram_webhook_updates
            SET processed_at = @now,
                lease_id = NULL
            WHERE update_id = @updateId AND lease_id = @leaseId
            """,
            connection);
        command.Parameters.AddWithValue("now", clock.GetUtcNow());
        command.Parameters.AddWithValue("updateId", updateId);
        command.Parameters.AddWithValue("leaseId", leaseId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task RescheduleAsync(
        long updateId,
        Guid leaseId,
        int attempts,
        DateTimeOffset nextAvailableAt,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await connections.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            UPDATE support.telegram_webhook_updates
            SET attempts = @attempts,
                available_at = @nextAvailableAt,
                lease_id = NULL
            WHERE update_id = @updateId AND lease_id = @leaseId
            """,
            connection);
        command.Parameters.AddWithValue("attempts", attempts);
        command.Parameters.AddWithValue("nextAvailableAt", nextAvailableAt);
        command.Parameters.AddWithValue("updateId", updateId);
        command.Parameters.AddWithValue("leaseId", leaseId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<int> PruneProcessedAsync(
        DateTimeOffset olderThanUtc,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        await using var connection = await connections.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            WITH victims AS (
                SELECT update_id
                FROM support.telegram_webhook_updates
                WHERE processed_at IS NOT NULL
                  AND processed_at < @olderThan
                ORDER BY update_id
                LIMIT @batchSize
                FOR UPDATE SKIP LOCKED
            )
            DELETE FROM support.telegram_webhook_updates target
            USING victims
            WHERE target.update_id = victims.update_id
            """,
            connection);
        command.Parameters.AddWithValue("olderThan", olderThanUtc.ToUniversalTime());
        command.Parameters.AddWithValue("batchSize", batchSize);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
