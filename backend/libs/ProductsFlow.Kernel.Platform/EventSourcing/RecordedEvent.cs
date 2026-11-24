namespace ProductsFlow.Kernel.Platform.EventSourcing;

/// <summary>
/// Хранит неизменяемое событие с последовательной версией внутри потока.
/// </summary>
/// <param name="Version">Номер события в потоке, начиная с <c>1</c>.</param>
/// <param name="Event">Сохранённые данные, идентичность и метаданные события.</param>
public sealed record RecordedEvent(long Version, PendingEvent Event);
