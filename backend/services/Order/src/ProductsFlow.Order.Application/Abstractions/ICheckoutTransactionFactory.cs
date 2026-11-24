namespace ProductsFlow.Order.Application.Abstractions;

/// <summary>
/// Создаёт независимую транзакцию оформления и запуска саги.
/// </summary>
public interface ICheckoutTransactionFactory
{
    /// <summary>
    /// Открывает транзакцию, отменяемую при освобождении без явной фиксации.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены открытия транзакции.</param>
    /// <returns>Изолированная транзакция с репозиториями и outbox запуска.</returns>
    Task<ICheckoutTransaction> BeginAsync(CancellationToken cancellationToken = default);
}
