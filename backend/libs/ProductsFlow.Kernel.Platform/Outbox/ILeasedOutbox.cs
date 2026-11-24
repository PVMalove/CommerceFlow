namespace ProductsFlow.Kernel.Platform.Outbox;

/// <summary>Короткие операции захвата и обработки outbox с ограниченной по времени арендой.</summary>
public interface ILeasedOutbox
{
    /// <summary>Атомарно захватывает готовые сообщения и освобождает соединение перед публикацией.</summary>
    /// <param name="limit">Максимальное число сообщений.</param>
    /// <param name="now">Текущее время.</param>
    /// <param name="leaseId">Уникальный токен захвата пакета.</param>
    /// <param name="leaseUntil">Срок следующего допустимого захвата.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Захваченный пакет.</returns>
    Task<IReadOnlyList<OutboxMessage>> ClaimAsync(int limit, DateTimeOffset now, Guid leaseId,
        DateTimeOffset leaseUntil, CancellationToken cancellationToken);

    /// <summary>Сохраняет результаты пакета только для строк, которыми всё ещё владеет аренда.</summary>
    /// <param name="leaseId">Токен владения пакетом.</param>
    /// <param name="messages">Результаты отдельных публикаций.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Задача сохранения результатов.</returns>
    Task CompleteAsync(Guid leaseId, IReadOnlyList<OutboxMessage> messages, CancellationToken cancellationToken);
}
