using MassTransit;

namespace ProductsFlow.Order.Sagas;

/// <summary>
/// Сохранённое состояние оркестратора заказа; идентификатор совпадает с OrderId.
/// </summary>
public sealed class OrderSagaState : SagaStateMachineInstance
{
    /// <summary>
    /// Идентификатор заказа и ключ корреляции.
    /// </summary>
    public Guid CorrelationId
    {
        get;
        set;
    }

    /// <summary>
    /// Сохранённое состояние MassTransit.
    /// </summary>
    public string CurrentState
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Снимок позиций и цен в JSON.
    /// </summary>
    public string LinesJson
    {
        get;
        set;
    } = "[]";

    /// <summary>
    /// Сумма подтверждённых позиций в копейках.
    /// </summary>
    public long AmountKopecks
    {
        get;
        set;
    }

    /// <summary>
    /// Токен PSP, удаляемый после отправки авторизации.
    /// </summary>
    public string? PaymentMethodToken
    {
        get;
        set;
    }

    /// <summary>
    /// Известная авторизация платежа.
    /// </summary>
    public Guid? AuthorizationId
    {
        get;
        set;
    }

    /// <summary>
    /// Причина ошибки или отмены.
    /// </summary>
    public string? FailureReason
    {
        get;
        set;
    }

    /// <summary>
    /// Отмена запрошена покупателем.
    /// </summary>
    public bool CancelRequested
    {
        get;
        set;
    }

    /// <summary>
    /// Версия освобождения; поздний новый резерв требует отдельной операции компенсации.
    /// </summary>
    public int CompensationVersion
    {
        get;
        set;
    }

    /// <summary>
    /// Освобождение товаров подтверждено.
    /// </summary>
    public bool ReleaseConfirmed
    {
        get;
        set;
    }

    /// <summary>
    /// Отмена авторизации подтверждена либо не требуется.
    /// </summary>
    public bool VoidConfirmed
    {
        get;
        set;
    } = true;

    /// <summary>
    /// Основной процесс завершён; поздние ответы ещё принимаются.
    /// </summary>
    public bool IsTerminal
    {
        get;
        set;
    }

    /// <summary>
    /// Сохранённый срок ожидания очередного ответа.
    /// </summary>
    public DateTime DeadlineUtc
    {
        get;
        set;
    }

    /// <summary>
    /// Версия срока ожидания для отсечения устаревших таймаутов.
    /// </summary>
    public Guid TimeoutId
    {
        get;
        set;
    }

    /// <summary>
    /// Сообщение таймаута уже записано в outbox.
    /// </summary>
    public bool TimeoutDispatched
    {
        get;
        set;
    }
}
