namespace ProductsFlow.Payment.Domain.ValueObjects;

/// <summary>
/// Допустимые состояния или результаты доменной операции.
/// </summary>
public enum PspCaptureLookupOutcome
{
    /// <summary>
    /// Списание подтверждено.
    /// </summary>
    Captured,

    /// <summary>
    /// Запрошенная запись или операция не найдена.
    /// </summary>
    NotFound
}
