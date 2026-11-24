namespace ProductsFlow.Kernel.Domain.Abstractions;

/// <summary>
/// Контракт события агрегата, пригодного для записи в outbox.
/// </summary>
public interface IDomainEvent
{
    /// <summary>
    /// Идентификатор доменного события.
    /// </summary>
    Guid EventId
    {
        get;
    }

    /// <summary>
    /// Время возникновения события в UTC.
    /// </summary>
    DateTimeOffset OccurredOnUtc
    {
        get;
    }

    /// <summary>
    /// Версионированное имя межсервисного события.
    /// </summary>
    string EventType
    {
        get;
    }

    /// <summary>
    /// Имя вида агрегата для маршрутизации события.
    /// </summary>
    string AggregateType
    {
        get;
    }

    /// <summary>
    /// Идентификатор агрегата, породившего событие.
    /// </summary>
    Guid AggregateId
    {
        get;
    }

    /// <summary>
    /// Возвращает полезную нагрузку события в формате межсервисного контракта.
    /// </summary>
    /// <returns>Набор полей межсервисного контракта события.</returns>
    IReadOnlyDictionary<string, object?> ToPayload();
}
