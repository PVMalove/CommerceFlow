namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Читает результат публикации из настоящей таблицы outbox без ручного SQL.
/// </summary>
internal sealed class CatalogOutboxProbeRow
{
    /// <summary>
    /// Идентификатор сообщения, сохраняемый при повторной доставке.
    /// </summary>
    public long Id { get; set; }
    /// <summary>
    /// Идентификатор товара, породившего событие.
    /// </summary>
    public Guid AggregateId { get; set; }
    /// <summary>
    /// Версионированный тип события и routing key.
    /// </summary>
    public string EventType { get; set; } = "";
    /// <summary>
    /// Момент подтверждённой отправки либо <c>null</c> до подтверждения.
    /// </summary>
    public DateTimeOffset? PublishedAt { get; set; }
    /// <summary>
    /// Число неуспешных попыток публикации.
    /// </summary>
    public int Attempts { get; set; }
    /// <summary>
    /// Минимальное время следующей попытки либо <c>null</c> без задержки.
    /// </summary>
    public DateTimeOffset? NextAttemptAt { get; set; }
}
