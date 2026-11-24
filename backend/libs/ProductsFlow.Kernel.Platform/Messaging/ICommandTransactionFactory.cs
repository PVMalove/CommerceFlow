namespace ProductsFlow.Kernel.Platform.Messaging;

/// <summary>
/// Создание независимых транзакций обработки команд.
/// </summary>
public interface ICommandTransactionFactory
{
    /// <summary>
    /// Открывает транзакцию; освобождение без фиксации отменяет её изменения.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Новая транзакция, которую требуется явно зафиксировать либо освободить для отмены.</returns>
    Task<ICommandTransaction> BeginAsync(CancellationToken cancellationToken);
}
