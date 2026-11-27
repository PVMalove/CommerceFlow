namespace ProductsFlow.Payment.Domain.ValueObjects;

/// <summary>
/// Допустимые состояния или результаты доменной операции.
/// </summary>
public enum PspCaptureLookupOutcome
{
    /// <summary>
    /// Провайдер подтвердил списание.
    /// </summary>
    Captured,

    /// <summary>
    /// Провайдер подтвердил отсутствие списания по этому ключу. После этого можно начать новую попытку.
    /// </summary>
    NotFound,
    
    /// <summary>
    /// Провайдер пока не может подтвердить ни списание, ни его отсутствие. Нужна следующая сверка.
    /// </summary>
    Unknown
}
