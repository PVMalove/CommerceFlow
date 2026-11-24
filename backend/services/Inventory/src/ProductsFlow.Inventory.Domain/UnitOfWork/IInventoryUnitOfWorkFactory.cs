namespace ProductsFlow.Inventory.Domain.UnitOfWork;

/// <summary>
/// Открывает изолированную транзакцию остатков и резервов с отдельной областью зависимостей.
/// </summary>
public interface IInventoryUnitOfWorkFactory
{
    /// <summary>
    /// Создаёт unit of work; освобождение без commit отменяет изменения.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены открытия подключения и транзакции.</param>
    /// <param name="actorId">Проверенный инициатор аудита либо <c>null</c>.</param>
    /// <param name="traceContext">Разрешённый контекст трассировки либо <c>null</c>.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит владеющую транзакцией границу записи.</returns>
    Task<IInventoryUnitOfWork> BeginAsync(
        CancellationToken cancellationToken = default,
        string? actorId = null,
        string? traceContext = null);
}
