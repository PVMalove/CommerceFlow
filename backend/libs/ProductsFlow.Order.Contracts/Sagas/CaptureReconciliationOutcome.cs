namespace ProductsFlow.Order.Contracts.Sagas;

/// <summary>
/// Подтверждённый результат сверки списания у платёжного провайдера.
/// </summary>
public enum CaptureReconciliationOutcome
{
    /// <summary>
    /// Провайдер подтвердил списание.
    /// </summary>
    Captured,

    /// <summary>
    /// Провайдер гарантирует отсутствие списания; компенсация безопасна.
    /// </summary>
    NotCaptured,

    /// <summary>
    /// Результат всё ещё неизвестен; требуется следующая сверка.
    /// </summary>
    Unknown
}
