namespace ProductsFlow.Catalog.Domain.Specifications;

/// <summary>
/// Факт атомарно завершённой обработки события из outbox единственного доверенного Identity.
/// </summary>
/// <param name="MessageId">Положительный номер outbox Identity.</param>
/// <param name="EventType">Версионированный тип события.</param>
/// <param name="ProcessedAt">Время обработки в UTC.</param>
/// <param name="TraceContext">Контекст распределённой трассировки либо <c>null</c>.</param>
public sealed record ProcessedIdentityEvent(
    long MessageId,
    string EventType,
    DateTimeOffset ProcessedAt,
    string? TraceContext);
