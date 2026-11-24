namespace ProductsFlow.Kernel.Platform.Outbox;

/// <summary>
/// Пакетная отправка событий с сохранением подтверждений и сроков повторов.
/// </summary>
/// <param name="transactions">Фабрика независимых транзакций обработки.</param>
/// <param name="transport">Транспорт событий с подтверждениями отправки.</param>
/// <param name="clock">Источник текущего времени для сроков отправки и повторов.</param>
/// <param name="batchSize">Максимальное количество сообщений за один проход.</param>
/// <param name="publishTimeout">Предельное время подтверждения; <c>null</c> выбирает значение по умолчанию.</param>
public sealed class OutboxPublisher(
    IOutboxTransactionFactory transactions,
    IOutboxTransport transport,
    TimeProvider clock,
    int batchSize = 50,
    TimeSpan? publishTimeout = null)
{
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
            var leaseId = Guid.NewGuid();
            var now = clock.GetUtcNow();
            var leaseUntil = now + (publishTimeout ?? TimeSpan.FromSeconds(5)) * batchSize + TimeSpan.FromSeconds(30);
            var claimed = await leases.ClaimAsync(batchSize, now, leaseId, leaseUntil, cancellationToken);
            if (claimed.Count == 0)
            {
                return 0;
            }

            var completed = new OutboxMessage[claimed.Count];
            for (var index = 0; index < claimed.Count; index++)
            {
                completed[index] = await PublishAsync(claimed[index], cancellationToken);
            }

            await leases.CompleteAsync(leaseId, completed, cancellationToken);
            return completed.Length;
        }

        await using var transaction = await transactions.BeginAsync(cancellationToken);
        var rows = await transaction.ClaimUnpublishedAsync(batchSize, clock.GetUtcNow(), cancellationToken);
        foreach (var row in rows)
        {
            await transaction.SaveAsync(await PublishAsync(row, cancellationToken), cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return rows.Count;
    }

    private async Task<OutboxMessage> PublishAsync(OutboxMessage row, CancellationToken cancellationToken)
    {
        bool confirmed;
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

        var now = clock.GetUtcNow();
        if (confirmed)
        {
            return row with { PublishedAt = now, NextAttemptAt = null };
        }

        var attempts = checked(row.Attempts + 1);
        return row with
        {
            Attempts = attempts,
            NextAttemptAt = now + Outbox.ComputeBackoff(attempts)
        };
    }
}
