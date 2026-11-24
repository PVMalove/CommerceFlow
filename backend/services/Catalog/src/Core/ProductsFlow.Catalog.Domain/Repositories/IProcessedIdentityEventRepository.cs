using ProductsFlow.Catalog.Domain.Specifications;

namespace ProductsFlow.Catalog.Domain.Repositories;

/// <summary>
/// Фиксирует inbox Identity в той же транзакции, что и изменения владельца.
/// </summary>
public interface IProcessedIdentityEventRepository
{
    /// <summary>
    /// Захватывает сообщение; конкурентный повтор ожидает завершения исходной транзакции.
    /// </summary>
    /// <param name="messageId">Положительный номер outbox Identity.</param>
    /// <param name="eventType">Проверенный тип события Identity.</param>
    /// <param name="traceContext">Контекст трассировки либо <c>null</c>.</param>
    /// <param name="cancellationToken">Токен отмены сохранения.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой равен <c>true</c> для первого захвата и <c>false</c> для дубликата.</returns>
    Task<bool> TryClaimAsync(
        long messageId,
        string eventType,
        string? traceContext,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает сведения о завершённой или ожидающей фиксации обработке в текущей транзакции.
    /// </summary>
    /// <param name="messageId">Номер outbox Identity.</param>
    /// <param name="cancellationToken">Токен отмены чтения.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит запись либо <c>null</c>.</returns>
    Task<ProcessedIdentityEvent?> GetAsync(long messageId, CancellationToken cancellationToken = default);
}
