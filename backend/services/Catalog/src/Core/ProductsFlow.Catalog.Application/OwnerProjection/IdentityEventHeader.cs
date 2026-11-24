namespace ProductsFlow.Catalog.Application.OwnerProjection;

/// <summary>
/// Проверенные метаданные события из outbox Identity.
/// </summary>
/// <param name="MessageId">Положительный номер outbox, общий для дедупликации и версии проекции.</param>
/// <param name="EventType">Поддерживаемый тип события пользователя.</param>
public sealed record IdentityEventHeader(long MessageId, string EventType);
