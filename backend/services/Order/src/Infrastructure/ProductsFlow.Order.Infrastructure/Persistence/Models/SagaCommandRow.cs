namespace ProductsFlow.Order.Infrastructure.Persistence.Models;

internal sealed class SagaCommandRow
{
    /// <summary>
    /// Идентификатор записи.
    /// </summary>
    public Guid Id
    {
        get;
        set;
    }

    /// <summary>
    /// Идентификатор заказа.
    /// </summary>
    public Guid OrderId
    {
        get;
        set;
    }

    /// <summary>
    /// Версионированное имя команды для маршрутизации.
    /// </summary>
    public string CommandType
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Полезная нагрузка сообщения в формате межсервисного контракта.
    /// </summary>
    public string Payload
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Время подтверждения отправки либо null.
    /// </summary>
    public DateTimeOffset? PublishedAt
    {
        get;
        set;
    }

    /// <summary>
    /// Число неуспешных попыток.
    /// </summary>
    public int Attempts
    {
        get;
        set;
    }

    /// <summary>
    /// Срок следующей попытки либо null.
    /// </summary>
    public DateTimeOffset? NextAttemptAt
    {
        get;
        set;
    }
}
