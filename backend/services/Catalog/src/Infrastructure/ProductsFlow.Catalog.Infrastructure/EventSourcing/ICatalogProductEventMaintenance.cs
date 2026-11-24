namespace ProductsFlow.Catalog.Infrastructure.EventSourcing;

/// <summary>
/// Запускает явный импорт исходного состояния и восстановление витрины из потоков товара.
/// </summary>
public interface ICatalogProductEventMaintenance
{
    /// <summary>
    /// Проверяет наличие старых строк витрины без исходного потока событий.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены проверки.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит <c>true</c>, если требуется явный импорт.</returns>
    Task<bool> HasUnimportedProductsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Импортирует пакет товаров без истории одним исходным событием на товар, сохраняя поисковую ревизию.
    /// </summary>
    /// <param name="batchSize">Максимальный размер пакета от 1 до 1000; строки других транзакций пропускаются.</param>
    /// <param name="cancellationToken">Токен отмены; незавершённый пакет откатывается целиком.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит число импортированных товаров; <c>0</c> возможно при отсутствии свободных строк.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="batchSize"/> вне допустимого диапазона.</exception>
    /// <exception cref="InvalidDataException">Старое состояние не удовлетворяет инвариантам восстановленного агрегата.</exception>
    Task<int> ImportBatchAsync(int batchSize = 100, CancellationToken cancellationToken = default);

    /// <summary>
    /// Импортирует доступные старые записи пакетами без изменения аудита и outbox.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены между пакетами и внутри транзакции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит общее число импортированных товаров.</returns>
    /// <exception cref="InvalidOperationException">Остались записи, занятые другой транзакцией; команду требуется повторить после её завершения.</exception>
    Task<long> ImportAllAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Восстанавливает строку витрины из истории либо удаляет её для терминально удалённого товара.
    /// </summary>
    /// <param name="productId">Идентификатор потока товара.</param>
    /// <param name="cancellationToken">Токен отмены восстановления.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит <c>false</c> при отсутствии потока, иначе <c>true</c>.</returns>
    Task<bool> RebuildAsync(Guid productId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Восстанавливает витрину всех потоков товара, включая сохранённые удаления.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены между независимыми транзакциями восстановления.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит число обработанных потоков.</returns>
    Task<int> RebuildAllAsync(CancellationToken cancellationToken = default);
}
