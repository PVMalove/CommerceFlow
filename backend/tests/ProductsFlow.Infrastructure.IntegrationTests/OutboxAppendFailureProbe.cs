namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Запоминает событие, после записи которого тест однократно прерывает составную транзакцию.
/// </summary>
internal sealed class OutboxAppendFailureProbe
{
    internal bool FailNext { get; set; } = true;
    internal Guid FailedAggregateId { get; set; }
}
