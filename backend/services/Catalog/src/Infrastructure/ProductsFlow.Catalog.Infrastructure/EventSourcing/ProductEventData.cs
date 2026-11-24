namespace ProductsFlow.Catalog.Infrastructure.EventSourcing;

/// <summary>
/// Версионирует внутренние данные истории независимо от публичного AMQP-payload.
/// </summary>
/// <param name="SchemaVersion">Версия внутреннего конверта; сейчас поддерживается <c>1</c>.</param>
/// <param name="UserId">Владелец товара, включая событие удаления.</param>
/// <param name="SearchRevision">Поисковая ревизия события, независимая от версии потока.</param>
/// <param name="State">Полное предметное состояние события либо <c>null</c> для удаления.</param>
internal sealed record ProductEventData(
    int SchemaVersion,
    Guid UserId,
    int SearchRevision,
    ProductEventStateData? State);
