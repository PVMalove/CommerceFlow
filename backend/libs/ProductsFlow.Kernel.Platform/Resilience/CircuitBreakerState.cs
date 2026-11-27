namespace ProductsFlow.Kernel.Platform.Resilience;

/// <summary>
/// Состояние автоматического выключателя (Circuit Breaker) для защиты от каскадных отказов.
/// </summary>
public enum CircuitBreakerState
{
    /// <summary>Штатная работа: все запросы пропускаются.</summary>
    Closed = 0,

    /// <summary>Разрыв цепи: запросы немедленно отклоняются (fail-fast) до окончания паузы восстановления.</summary>
    Open = 1,

    /// <summary>Пробное восстановление: пропускается пробный запрос для проверки работоспособности upstream.</summary>
    HalfOpen = 2
}
