namespace ProductsFlow.Payment.Domain.ValueObjects;

/// <summary>
/// Допустимые состояния или результаты доменной операции.
/// </summary>
public enum PspCaptureOutcome
{
    /// <summary>
    /// Списание подтверждено.
    /// </summary>
    Captured,

    /// <summary>
    /// Результат операции ещё не подтверждён.
    /// </summary>
    Unknown
}
