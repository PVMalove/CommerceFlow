namespace ProductsFlow.Kernel.Platform.Outbox;

// Implementations claim rows under a database transaction using FOR UPDATE SKIP LOCKED.
/// <summary>
/// Блокировка и обновление исходящих событий в одной транзакции.
/// </summary>
public interface IOutboxTransaction : IAsyncDisposable
{
    /// <summary>
    /// Блокирует готовые к отправке записи outbox, пропуская записи других обработчиков.
    /// </summary>
    /// <param name="limit">Максимальное количество записей в странице или пакете.</param>
    /// <param name="now">Текущее время для расчёта срока действия или готовности отправки.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Снимок найденных записей; пустая коллекция, если подходящих записей нет.</returns>
    Task<IReadOnlyList<OutboxMessage>> ClaimUnpublishedAsync(int limit, DateTimeOffset now,
        CancellationToken cancellationToken);

    /// <summary>
    /// Сохраняет подготовленные изменения в текущей транзакции без её фиксации.
    /// </summary>
    /// <param name="message">Исходящее событие либо запись outbox.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task SaveAsync(OutboxMessage message, CancellationToken cancellationToken);

    /// <summary>
    /// Пакетно сохраняет подготовленные изменения в текущей транзакции без N отдельных <c>UPDATE</c>-запросов.
    /// </summary>
    /// <param name="messages">Пакет обновлённых сообщений outbox.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    async Task SaveBatchAsync(IReadOnlyList<OutboxMessage> messages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        foreach (var message in messages)
        {
            await SaveAsync(message, cancellationToken);
        }
    }

    /// <summary>
    /// Фиксирует изменения текущей транзакции.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task CommitAsync(CancellationToken cancellationToken);
}
