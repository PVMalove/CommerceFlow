using System.Text.Json;
using Npgsql;
using Microsoft.EntityFrameworkCore;
using EFCore.PostgresExtensions.Extensions;
using EFCore.PostgresExtensions.Enums;
using ProductsFlow.Order.Infrastructure.Persistence;
using ProductsFlow.Kernel.Platform.Messaging;

namespace ProductsFlow.Order.Infrastructure.Outbox;

/// <summary>
/// Пакетная отправка команд саги из PostgreSQL с подтверждениями брокера и повторами.
/// </summary>
/// <param name="source">Пул подключений PostgreSQL, принадлежащий вызывающей стороне.</param>
/// <param name="publisher">Транспорт исходящих сообщений с подтверждениями.</param>
/// <param name="clock">Источник текущего времени для сроков отправки и повторов.</param>
/// <param name="batchSize">Максимальное количество сообщений за один проход.</param>
/// <param name="publishTimeout">Предельное время подтверждения; <c>null</c> выбирает значение по умолчанию.</param>
public sealed class PostgresSagaOutboxPublisher(
    NpgsqlDataSource source,
    ICommandPublisher publisher,
    TimeProvider clock,
    int batchSize = 20,
    TimeSpan? publishTimeout = null)
{
    /// <summary>
    /// Блокирует пакет команд саги и отмечает отправку только после подтверждения брокера.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    /// <exception cref="InvalidOperationException">Заблокированная запись outbox исчезла до сохранения результата.</exception>
    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        await using var context =
            new OrderDbContext(new DbContextOptionsBuilder<OrderDbContext>().UseNpgsql(source).Options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var rows = await context.SagaCommands.AsNoTracking()
            .Where(row => row.PublishedAt == null && (row.NextAttemptAt == null || row.NextAttemptAt <= now))
            .OrderBy(row => row.Id).Take(batchSize).ForUpdate(LockBehavior.SkipLocked).ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(publishTimeout ?? TimeSpan.FromSeconds(5));
            using var json = JsonDocument.Parse(row.Payload);
            var command = new CommandEnvelope(row.Id, row.CommandType, row.Id, row.OrderId.ToString(),
                json.RootElement.Clone());
            bool confirmed;
            try
            {
                confirmed = await publisher.PublishAsync(command, timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                confirmed = false;
            }
            catch (Exception exception) when (exception is TimeoutException or IOException)
            {
                confirmed = false;
            }

            var attempts = confirmed ? row.Attempts : checked(row.Attempts + 1);
            now = clock.GetUtcNow();
            DateTimeOffset? publishedAt = confirmed ? now : null;
            DateTimeOffset? nextAttemptAt = confirmed ? null : now + ComputeBackoff(attempts);
            var affected = await context.SagaCommands.Where(pending => pending.Id == row.Id).ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(pending => pending.PublishedAt, publishedAt)
                    .SetProperty(pending => pending.Attempts, attempts)
                    .SetProperty(pending => pending.NextAttemptAt, nextAttemptAt), cancellationToken);
            if (affected != 1) throw new InvalidOperationException("Saga outbox row disappeared while locked.");
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private static TimeSpan ComputeBackoff(int attempts) =>
        TimeSpan.FromSeconds(Math.Min(2 * Math.Pow(2, Math.Min(attempts - 1, 5)), 60));
}
