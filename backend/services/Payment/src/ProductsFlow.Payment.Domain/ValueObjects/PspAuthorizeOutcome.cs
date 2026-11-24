namespace ProductsFlow.Payment.Domain.ValueObjects;

/// <summary>
/// Допустимые состояния или результаты доменной операции.
/// </summary>
public enum PspAuthorizeOutcome
{
    /// <summary>
    /// Провайдер подтвердил успешную операцию.
    /// </summary>
    Success,

    /// <summary>
    /// Провайдер отклонил операцию.
    /// </summary>
    Decline,

    /// <summary>
    /// Ответ провайдера не получен вовремя.
    /// </summary>
    Timeout
}
