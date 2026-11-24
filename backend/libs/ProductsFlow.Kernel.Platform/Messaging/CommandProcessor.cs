namespace ProductsFlow.Kernel.Platform.Messaging;

/// <summary>
/// Атомарная дедупликация команд и выполнение обработчика в транзакции.
/// </summary>
/// <param name="transactions">Фабрика независимых транзакций обработки.</param>
public sealed class CommandProcessor(ICommandTransactionFactory transactions)
{
    /// <summary>
    /// Дедуплицирует команду и выполняет обработчик в одной транзакции; дубликат только фиксирует проверку inbox.
    /// </summary>
    /// <param name="command">Конверт команды с ключами корреляции и дедупликации.</param>
    /// <param name="traceContext">Контекст трассировки; <c>null</c> означает его отсутствие.</param>
    /// <param name="handler">Обработчик бизнес-операции; исключение отменяет успешную обработку сообщения.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public async Task ProcessAsync(CommandEnvelope command, string? traceContext,
        Func<ICommandTransaction, CommandEnvelope, CancellationToken, Task> handler,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await transactions.BeginAsync(cancellationToken);
        if (await transaction.TryClaimAsync(command, traceContext, cancellationToken))
        {
            await handler(transaction, command, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }
}
