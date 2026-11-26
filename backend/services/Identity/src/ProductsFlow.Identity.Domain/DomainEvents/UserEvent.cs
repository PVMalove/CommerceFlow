using ProductsFlow.Identity.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Abstractions;

namespace ProductsFlow.Identity.Domain.DomainEvents;

/// <summary>
/// Межсервисное событие жизненного цикла пользователя.
/// </summary>
/// <param name="EventType">Версионированное имя события.</param>
/// <param name="UserId">Идентификатор пользователя.</param>
/// <param name="Email">Проверенный адрес электронной почты пользователя; <c>null</c> означает отсутствие значения.</param>
/// <param name="Role">Роль участника, определяющая доступные операции; <c>null</c> означает отсутствие значения.</param>
public sealed record UserEvent(string EventType, Guid UserId, string? Email = null, Role? Role = null) : IDomainEvent
{
    /// <summary>Корреляция запроса и завершения деактивации.</summary>
    public Guid? OperationId
    {
        get;
        init;
    }

    /// <summary>
    /// Идентификатор доменного события.
    /// </summary>
    public Guid EventId
    {
        get;
    } = Guid.NewGuid();

    /// <summary>
    /// Время возникновения события в UTC.
    /// </summary>
    public DateTimeOffset OccurredOnUtc
    {
        get;
    } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Имя вида агрегата для маршрутизации события.
    /// </summary>
    public string AggregateType => "User";

    /// <summary>
    /// Идентификатор агрегата, породившего событие.
    /// </summary>
    public Guid AggregateId => UserId;

    /// <summary>
    /// Возвращает полезную нагрузку события в формате межсервисного контракта.
    /// </summary>
    /// <returns>Набор полей межсервисного контракта события.</returns>
    public IReadOnlyDictionary<string, object?> ToPayload()
    {
        var payload = new Dictionary<string, object?>
        {
            ["user_id"] = UserId.ToString()
        };
        if (OperationId is { } operationId)
        {
            payload["operation_id"] = operationId;
        }

        if (EventType == "user.registered.v1")
        {
            payload["email"] = Email;
        }

        if (EventType == "user.role_changed.v1")
        {
            payload["role"] = Role?.ToString().ToLowerInvariant();
        }

        return payload;
    }
}
