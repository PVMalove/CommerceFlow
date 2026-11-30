using System.Diagnostics;

namespace ProductsFlow.Kernel.Platform.Outbox;

/// <summary>
/// Пакетная отправка событий с сохранением подтверждений, сроков повторов и безопасной фиксацией частичных пакетов.
/// </summary>
/// <param name="transactions">Фабрика независимых транзакций обработки.</param>
/// <param name="transport">Транспорт событий с подтверждениями отправки.</param>
/// <param name="clock">Источник текущего времени для сроков отправки и повторов.</param>
/// <param name="batchSize">Максимальное количество сообщений за один проход.</param>
/// <param name="publishTimeout">Предельное время подтверждения; <c>null</c> выбирает значение по умолчанию.</param>
/// <param name="leaseDuration">Явный срок аренды пакета для <see cref="ILeasedOutbox"/>; <c>null</c> рассчитывается из размера пакета.</param>
/// <param name="metrics">Опциональные метрики захвата, публикации, фиксации и лага commit → confirm.</param>
public sealed class OutboxPublisher(
    IOutboxTransactionFactory transactions,
    IOutboxTransport transport,
    TimeProvider clock,
    int batchSize = 50,
    TimeSpan? publishTimeout = null,
    TimeSpan? leaseDuration = null,
    OutboxMetrics? metrics = null)
{
    private static readonly TimeSpan PartialFlushTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Отправляет пакет событий и сохраняет подтверждения либо сроки следующих попыток.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public async Task RunOnceAsync(CancellationToken cancellationToken = default) =>
        _ = await RunBatchAsync(cancellationToken);

    /// <summary>Публикует пакет и возвращает число взятых сообщений для планирования опроса.</summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Количество взятых сообщений.</returns>
    public async Task<int> RunBatchAsync(CancellationToken cancellationToken = default)
    {
        if (transactions is ILeasedOutbox leases)
        {
            return await RunLeasedBatchAsync(leases, cancellationToken);
        }

        var claimStart = Stopwatch.GetTimestamp();
        await using var transaction = await transactions.BeginAsync(cancellationToken);
        var rows = await transaction.ClaimUnpublishedAsync(batchSize, clock.GetUtcNow(), cancellationToken);
        metrics?.RecordClaim(Stopwatch.GetElapsedTime(claimStart).TotalMilliseconds, "transactional");
        if (rows.Count == 0)
        {
            await transaction.CommitAsync(cancellationToken);
            return 0;
        }

        var updated = new List<OutboxMessage>(rows.Count);
        foreach (var row in rows)
        {
            updated.Add(await PublishAsync(row, cancellationToken));
        }

        await transaction.SaveBatchAsync(updated, cancellationToken);

        var completeStart = Stopwatch.GetTimestamp();
        await transaction.CommitAsync(cancellationToken);
        metrics?.RecordComplete(Stopwatch.GetElapsedTime(completeStart).TotalMilliseconds, partial: false);
        return rows.Count;
    }

    private async Task<int> RunLeasedBatchAsync(ILeasedOutbox leases, CancellationToken cancellationToken)
    {
        var leaseId = Guid.NewGuid();
        var now = clock.GetUtcNow();
        var effectiveLeaseDuration = leaseDuration
                                     ?? (publishTimeout ?? TimeSpan.FromSeconds(5)) * batchSize + TimeSpan.FromSeconds(30);
        var leaseUntil = now + effectiveLeaseDuration;

        var claimStart = Stopwatch.GetTimestamp();
        var claimed = await leases.ClaimAsync(batchSize, now, leaseId, leaseUntil, cancellationToken);
        metrics?.RecordClaim(Stopwatch.GetElapsedTime(claimStart).TotalMilliseconds, "leased");
        if (claimed.Count == 0)
        {
            return 0;
        }

        var completed = new List<OutboxMessage>(claimed.Count);
        var interrupted = false;
        try
        {
            for (var index = 0; index < claimed.Count; index++)
            {
                completed.Add(await PublishAsync(claimed[index], cancellationToken));
            }
        }
        catch
        {
            interrupted = true;
            throw;
        }
        finally
        {
            // При частичном выполнении пакета (обрыв брокера или graceful shutdown после части подтверждений)
            // фиксируем только фактически обработанный префикс — неподтверждённый хвост останется на повтор после аренды.
            if (completed.Count > 0)
            {
                var completeStart = Stopwatch.GetTimestamp();
                if (interrupted)
                {
                    using var flushTimeout = new CancellationTokenSource(PartialFlushTimeout);
                    try
                    {
                        await leases.CompleteAsync(leaseId, completed, flushTimeout.Token);
                        metrics?.RecordComplete(Stopwatch.GetElapsedTime(completeStart).TotalMilliseconds, partial: true);
                    }
                    catch
                    {
                        // Не маскируем исходную причину прерывания публикации; подтверждённые события дедуплицируются консьюмерами.
                    }
                }
                else
                {
                    await leases.CompleteAsync(leaseId, completed, cancellationToken);
                    metrics?.RecordComplete(Stopwatch.GetElapsedTime(completeStart).TotalMilliseconds, partial: false);
                }
            }
        }

        return completed.Count;
    }

    private async Task<OutboxMessage> PublishAsync(OutboxMessage row, CancellationToken cancellationToken)
    {
        bool confirmed;
        var publishStart = Stopwatch.GetTimestamp();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(publishTimeout ?? TimeSpan.FromSeconds(5));
        try
        {
            confirmed = await transport.PublishAsync(row, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            confirmed = false;
        }
        catch (Exception exception) when (exception is TimeoutException or IOException)
        {
            confirmed = false;
        }

        var elapsedMs = Stopwatch.GetElapsedTime(publishStart).TotalMilliseconds;
        var now = clock.GetUtcNow();
        if (confirmed)
        {
            metrics?.RecordPublish(elapsedMs, confirmed: true, (now - row.OccurredAt).TotalSeconds);
            return row with { PublishedAt = now, NextAttemptAt = null };
        }

        metrics?.RecordPublish(elapsedMs, confirmed: false, commitToConfirmSeconds: null);
        var attempts = checked(row.Attempts + 1);
        return row with
        {
            Attempts = attempts,
            NextAttemptAt = now + Outbox.ComputeBackoff(attempts)
        };
    }
}
