namespace ProductsFlow.Catalog.Domain.UnitOfWork;

/// <summary>
/// Создание изолированных транзакций сервиса с явной фиксацией или отменой.
/// </summary>
public interface ICatalogUnitOfWorkFactory
{
    /// <summary>
    /// Открывает транзакцию; освобождение без фиксации отменяет её изменения.
    /// </summary>
    /// <param name="actorUserId">Проверенный инициатор либо <c>null</c> для фоновой операции.</param>
    /// <param name="traceContext">Сериализованный контекст трассировки либо <c>null</c>.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Новая транзакция, которую требуется явно зафиксировать либо освободить для отмены.</returns>
    Task<ICatalogUnitOfWork> BeginAsync(
        Guid? actorUserId = null,
        string? traceContext = null,
        CancellationToken cancellationToken = default);
}
