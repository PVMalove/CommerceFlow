using System.Text.Json;
using Npgsql;
using Microsoft.EntityFrameworkCore;
using EFCore.PostgresExtensions.Extensions;
using EFCore.PostgresExtensions.Enums;
using ProductsFlow.Persistence.Postgres.EntityFramework;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Persistence.Postgres.Outbox;

internal sealed class PostgresOutboxTransaction(NpgsqlConnection connection, NpgsqlTransaction transaction)
    : IOutboxTransaction
{
    /// <summary>
    /// Блокирует готовые к отправке записи outbox, пропуская записи других обработчиков.
    /// </summary>
    /// <param name="limit">Максимальное количество записей в странице или пакете.</param>
    /// <param name="now">Текущее время для расчёта срока действия или готовности отправки.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — снимок найденных записей; пустая коллекция, если подходящих записей нет.</returns>
    /// <exception cref="InvalidDataException">Сохранённая полезная нагрузка не является JSON-объектом.</exception>
    public async Task<IReadOnlyList<OutboxMessage>> ClaimUnpublishedAsync(int limit, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var context = await PostgresStorageContext.AttachAsync(connection, transaction, cancellationToken);
        var pending = await context.Events.AsNoTracking()
            .Where(row => row.PublishedAt == null && (row.NextAttemptAt == null || row.NextAttemptAt <= now))
            .OrderBy(row => row.Id).Take(limit).ForUpdate(LockBehavior.SkipLocked).ToListAsync(cancellationToken);
        return pending.Select(row => new OutboxMessage(row.Id, row.AggregateType, row.AggregateId, row.EventType,
            JsonSerializer.Deserialize<Dictionary<string, object?>>(row.Payload) ??
            throw new InvalidDataException("Outbox payload must be an object"), row.OccurredAt, row.PublishedAt,
            row.Attempts, row.NextAttemptAt, row.TraceContext)).ToArray();
    }

    /// <summary>
    /// Обновляет результат отправки заблокированной записи outbox.
    /// </summary>
    /// <param name="message">Исходящее событие либо запись outbox.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    /// <exception cref="InvalidOperationException">Обновляемая запись outbox отсутствует.</exception>
    public async Task SaveAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        await using var context = await PostgresStorageContext.AttachAsync(connection, transaction, cancellationToken);
        var affected = await context.Events.Where(row => row.Id == message.Id).ExecuteUpdateAsync(
            setters => setters.SetProperty(row => row.PublishedAt, message.PublishedAt)
                .SetProperty(row => row.Attempts, message.Attempts)
                .SetProperty(row => row.NextAttemptAt, message.NextAttemptAt), cancellationToken);
        if (affected != 1)
        {
            throw new InvalidOperationException("Outbox row disappeared within the transaction");
        }
    }

    /// <summary>
    /// Фиксирует изменения текущей транзакции.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

    /// <summary>
    /// Освобождает принадлежащие экземпляру ресурсы.
    /// </summary>
    /// <returns>Задача <see cref="ValueTask"/>, которая завершается после выполнения операции.</returns>
    public async ValueTask DisposeAsync()
    {
        await transaction.DisposeAsync();
        await connection.DisposeAsync();
    }
}
