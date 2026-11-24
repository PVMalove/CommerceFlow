using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Kernel.Platform.EventSourcing;

/// <summary>
/// Создаёт ожидаемые ошибки конкурентной записи и повторного использования идентичности события.
/// </summary>
public static class EventStoreErrors
{
    /// <summary>
    /// Возвращает конфликт ожидаемой версии; изменения следует перечитать и повторно проверить предметные правила.
    /// </summary>
    /// <returns>Ошибка категории конфликта без внутренних данных хранилища.</returns>
    public static DomainError VersionConflict() =>
        DomainError.Conflict("event_stream_version_conflict", "Поток событий изменён другим участником");

    /// <summary>
    /// Возвращает конфликт идентичности события, уже сохранённого в этой базе.
    /// </summary>
    /// <returns>Ошибка категории конфликта; новая запись не считается сохранённой.</returns>
    public static DomainError EventAlreadyRecorded() =>
        DomainError.Conflict("event_already_recorded", "Событие с таким идентификатором уже сохранено");
}
