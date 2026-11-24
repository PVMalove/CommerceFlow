using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Kernel.Platform.EventSourcing;

/// <summary>
/// Читает потоки и атомарно добавляет события с проверкой ожидаемой версии; фиксацией транзакции управляет вызывающий.
/// </summary>
public interface IEventStore
{
    /// <summary>
    /// Возвращает согласованный поток без генерации новых событий и внешних действий.
    /// </summary>
    /// <param name="stream">Непустой идентификатор потока.</param>
    /// <param name="forUpdate">Блокирует существующий поток до завершения активной транзакции при <c>true</c>.</param>
    /// <param name="cancellationToken">Токен отмены чтения.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит поток либо <c>null</c>, если он отсутствует.</returns>
    Task<EventStream?> ReadAsync(EventStreamId stream, bool forUpdate = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Добавляет непустой пакет с версиями после ожидаемой, оставляя commit вызывающей стороне.
    /// </summary>
    /// <param name="stream">Непустой идентификатор потока.</param>
    /// <param name="expectedVersion">Последняя известная версия; <c>0</c> требует отсутствующего потока.</param>
    /// <param name="events">Непустой пакет уникальных событий в порядке применения.</param>
    /// <param name="cancellationToken">Токен отмены добавления.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит новую версию либо конфликт без частичного добавления.</returns>
    Task<Result<long, DomainError>> AppendAsync(EventStreamId stream, long expectedVersion,
        IReadOnlyList<PendingEvent> events,
        CancellationToken cancellationToken = default);
}
