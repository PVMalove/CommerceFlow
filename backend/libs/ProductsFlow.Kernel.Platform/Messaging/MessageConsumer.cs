namespace ProductsFlow.Kernel.Platform.Messaging;

/// <summary>
/// Обработка доставки с подтверждениями, очередями повторов и dead-letter-маршрутом.
/// </summary>
/// <param name="retryPublisher">Публикация исходной доставки в очередь повтора.</param>
public sealed class MessageConsumer(IRetryPublisher retryPublisher)
{
    /// <summary>
    /// Обрабатывает доставку; при ошибке подтверждает её только после подтверждённой публикации повтора.
    /// </summary>
    /// <param name="delivery">Исходная доставка с историей повторов.</param>
    /// <param name="stageQueueNames">Упорядоченные имена очередей повторов.</param>
    /// <param name="handler">Обработчик бизнес-операции; исключение отменяет успешную обработку сообщения.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    /// <exception cref="InvalidOperationException">Транспорт не подтвердил публикацию доставки в очередь повтора.</exception>
    public async Task ProcessAsync(IIncomingDelivery delivery, IReadOnlyList<string> stageQueueNames,
        Func<CancellationToken, Task> handler, CancellationToken cancellationToken = default)
    {
        try
        {
            await handler(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            var stage = ConsumerRetry.NextStageIndex(delivery.DeathQueueNames, stageQueueNames);
            if (stage >= stageQueueNames.Count)
            {
                await delivery.RejectWithoutRequeueAsync(cancellationToken);
                return;
            }

            if (!await retryPublisher.PublishAsync(delivery, stageQueueNames[stage], cancellationToken))
            {
                throw new InvalidOperationException("Retry publication was not confirmed");
            }

            await delivery.AckAsync(cancellationToken);
            return;
        }

        await delivery.AckAsync(cancellationToken);
    }
}
