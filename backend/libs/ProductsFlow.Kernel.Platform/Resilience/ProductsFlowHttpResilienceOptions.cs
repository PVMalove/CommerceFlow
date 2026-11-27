namespace ProductsFlow.Kernel.Platform.Resilience;

/// <summary>
/// Параметры устойчивости межсервисных HTTP-клиентов: Circuit Breaker и Retry с Exponential Backoff + Full Jitter.
/// </summary>
public sealed class ProductsFlowHttpResilienceOptions
{
    /// <summary>
    /// Включает обработку устойчивости (Circuit Breaker + Retry). По умолчанию <c>true</c>.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Максимальное число повторных попыток при временном сбое (<c>0</c> отключает повторы, оставляя Circuit Breaker).
    /// </summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>
    /// Базовая задержка экспоненциального backoff в миллисекундах (перед применением Full Jitter).
    /// </summary>
    public int BaseRetryDelayMs { get; set; } = 100;

    /// <summary>
    /// Верхний предел задержки экспоненциального backoff в миллисекундах.
    /// </summary>
    public int MaxRetryDelayMs { get; set; } = 2_000;

    /// <summary>
    /// Количество последовательных сбоев для размыкания Circuit Breaker (<c>Closed -&gt; Open</c>).
    /// </summary>
    public int CircuitBreakerFailureThreshold { get; set; } = 5;

    /// <summary>
    /// Длительность состояния <see cref="CircuitBreakerState.Open"/> в секундах до пробного <c>HalfOpen</c>.
    /// </summary>
    public int CircuitBreakerBreakDurationSeconds { get; set; } = 15;

    /// <summary>
    /// Выполнять автоматические повторы только для идемпотентных HTTP-методов (<c>GET</c>, <c>HEAD</c>, <c>OPTIONS</c>, <c>PUT</c>, <c>DELETE</c>).
    /// </summary>
    public bool RetryOnlyIdempotentMethods { get; set; } = true;
}
