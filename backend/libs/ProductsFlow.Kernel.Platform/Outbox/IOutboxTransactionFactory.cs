namespace ProductsFlow.Kernel.Platform.Outbox;

/// <summary>
/// Создание независимых транзакций публикации outbox.
/// </summary>
public interface IOutboxTransactionFactory
{
    /// <summary>
    /// Открывает транзакцию; освобождение без фиксации отменяет её изменения.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Новая транзакция, которую требуется явно зафиксировать либо освободить для отмены.</returns>
    Task<IOutboxTransaction> BeginAsync(CancellationToken cancellationToken);
}
