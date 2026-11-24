using ProductsFlow.Kernel.Domain.Abstractions;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Прерывает операцию после настоящей записи outbox для проверки отката всех уже сохранённых частей.
/// </summary>
/// <param name="inner">Реальная запись outbox в транзакцию PostgreSQL.</param>
/// <param name="probe">Однократное управление отказом.</param>
internal sealed class FailAfterOutboxAppend(ITransactionalEventOutbox inner, OutboxAppendFailureProbe probe) : ITransactionalEventOutbox
{
    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">Включён однократный тестовый отказ после реальной записи.</exception>
    public async Task AppendAsync(IReadOnlyList<IDomainEvent> events, string? traceContext = null, CancellationToken cancellationToken = default)
    {
        await inner.AppendAsync(events, traceContext, cancellationToken);
        if (probe.FailNext)
        {
            probe.FailNext = false;
            probe.FailedAggregateId = events[0].AggregateId;
            throw new InvalidOperationException("Injected failure after durable outbox append.");
        }
    }
}
