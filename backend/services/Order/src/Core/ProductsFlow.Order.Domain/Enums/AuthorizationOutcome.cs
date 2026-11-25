namespace ProductsFlow.Order.Domain.Enums;

/// <summary>
/// Подтверждённый исход этапа авторизации платежа в оркестраторе саги.
/// </summary>
public enum AuthorizationOutcome
{
    /// <summary>
    /// Сумма успешно заблокирована (авторизована) у провайдера платежей.
    /// </summary>
    Authorized,

    /// <summary>
    /// Платёжный провайдер отклонил авторизацию.
    /// </summary>
    Declined,

    /// <summary>
    /// Истёк дедлайн ожидания ответа авторизации без подтверждённого результата.
    /// </summary>
    TimedOut
}
