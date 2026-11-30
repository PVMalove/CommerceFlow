using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Catalog.OutboxWorker;

/// <summary>
/// Создаёт издатель Outbox прямым конструктором (без рефлексии <c>ActivatorUtilities.CreateInstance</c>)
/// для транспорта текущего подключения RabbitMQ.
/// </summary>
/// <param name="transactions">Фабрика независимых транзакций Outbox (SQL Server или PostgreSQL).</param>
/// <param name="clock">Источник времени для сроков публикации и backoff.</param>
/// <param name="optionsMonitor">Параметры размера пакета, срока аренды и таймаута подтверждения.</param>
/// <param name="metrics">Метрики захвата, публикации и задержки commit → confirm.</param>
public sealed class CatalogOutboxPublisherFactory(
    IOutboxTransactionFactory transactions,
    TimeProvider clock,
    IOptionsMonitor<CatalogOutboxOptions> optionsMonitor,
    OutboxMetrics? metrics = null)
{
    /// <summary>
    /// Привязывает издатель к выделенному транспорту без передачи владения.
    /// </summary>
    /// <param name="transport">Транспорт, действующий до закрытия текущего подключения.</param>
    /// <returns>Издатель с независимыми транзакциями БД на каждый проход.</returns>
    public OutboxPublisher Create(IOutboxTransport transport)
    {
        var options = optionsMonitor.CurrentValue;
        return new OutboxPublisher(
            transactions,
            transport,
            clock,
            options.BatchSize,
            options.PublishTimeout,
            options.LeaseDuration,
            metrics);
    }
}
