namespace ProductsFlow.Order.Domain.ValueObjects;

/// <summary>
/// Допустимые состояния или результаты доменной операции.
/// </summary>
public enum AuthorizationOutcome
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
    /// Время ожидания авторизации истекло без подтверждённого результата.
    /// </summary>
    TimedOut
}
