namespace ProductsFlow.Payment.Domain.ValueObjects;

/// <summary>
/// Допустимые состояния или результаты авторизации.
/// </summary>
public enum PaymentAuthorizationStatus
{
    /// <summary>
    /// Сумма успешно авторизована.
    /// </summary>
    Authorized,

    /// <summary>
    /// Провайдер отклонил авторизацию.
    /// </summary>
    Declined,

    /// <summary>
    /// Результат авторизации не подтверждён.
    /// </summary>
    AuthorizationUnknown,

    /// <summary>
    /// Авторизация отменена.
    /// </summary>
    Voided,

    /// <summary>
    /// Списание подтверждено.
    /// </summary>
    Captured,

    /// <summary>
    /// Результат списания требует сверки.
    /// </summary>
    CaptureUnknown
}
