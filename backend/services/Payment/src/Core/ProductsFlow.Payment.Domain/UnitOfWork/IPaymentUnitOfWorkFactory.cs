namespace ProductsFlow.Payment.Domain.UnitOfWork;

/// <summary>
/// Создание изолированных транзакций сервиса с явной фиксацией или отменой.
/// </summary>
public interface IPaymentUnitOfWorkFactory
{
    /// <summary>
    /// Открывает транзакцию; освобождение без фиксации отменяет её изменения.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Новая транзакция, которую требуется явно зафиксировать либо освободить для отмены.</returns>
    Task<IPaymentUnitOfWork> BeginAsync(CancellationToken cancellationToken = default);
}
