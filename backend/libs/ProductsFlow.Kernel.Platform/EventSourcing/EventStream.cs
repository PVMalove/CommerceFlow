namespace ProductsFlow.Kernel.Platform.EventSourcing;

/// <summary>
/// Представляет согласованный префикс потока, достаточный для полного восстановления агрегата.
/// </summary>
/// <param name="Id">Идентичность потока.</param>
/// <param name="Version">Подтверждённая версия последнего возвращённого события.</param>
/// <param name="Events">События от версии <c>1</c> до <paramref name="Version"/> без пропусков.</param>
public sealed record EventStream(EventStreamId Id, long Version, IReadOnlyList<RecordedEvent> Events);
