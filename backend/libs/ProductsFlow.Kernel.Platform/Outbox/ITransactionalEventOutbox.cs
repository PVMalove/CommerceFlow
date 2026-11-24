using ProductsFlow.Kernel.Domain.Abstractions;

namespace ProductsFlow.Kernel.Platform.Outbox;

/// <summary>
/// Добавляет интеграционные события в outbox общей бизнес-транзакции без самостоятельного commit.
/// </summary>
public interface ITransactionalEventOutbox
{
    /// <summary>
    /// Сохраняет сообщения рядом с изменениями агрегата и его историей.
    /// </summary>
    /// <param name="events">Новые события, которые требуется опубликовать после commit.</param>
    /// <param name="traceContext">Разрешённый контекст трассировки либо <c>null</c>.</param>
    /// <param name="cancellationToken">Токен отмены добавления.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после записи сообщений в текущую транзакцию.</returns>
    Task AppendAsync(IReadOnlyList<IDomainEvent> events, string? traceContext = null,
        CancellationToken cancellationToken = default);
}
