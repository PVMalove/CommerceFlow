namespace ProductsFlow.Order.Infrastructure.Persistence.Models;

internal sealed class OrderRow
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
    /// Идентификатор пользователя.
    /// </summary>
    public Guid UserId
    {
        get;
        set;
    }

    /// <summary>
    /// Текущее состояние жизненного цикла.
    /// </summary>
    public string Status
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Сохранённое строковое имя этапа саги.
    /// </summary>
    public string SagaStep
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Причина неуспешного завершения; <c>null</c>, если причина не установлена.
    /// </summary>
    public string? FailureReason
    {
        get;
        set;
    }

    /// <summary>
    /// Время создания записи с часовым поясом.
    /// </summary>
    public DateTimeOffset CreatedAt
    {
        get;
        set;
    }

    /// <summary>
    /// Идентификатор известной авторизации платежа либо <c>null</c>.
    /// </summary>
    public Guid? PaymentAuthorizationId
    {
        get;
        set;
    }
}
