using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ProductsFlow.Kernel.Platform.Resilience;

/// <summary>
/// Потокобезопасный 3-состоянный Circuit Breaker (<c>Closed -&gt; Open -&gt; HalfOpen</c>)
/// с публикацией OpenTelemetry-метрик переходов и отклонённых вызовов.
/// </summary>
public sealed class ProductsFlowCircuitBreaker
{
    /// <summary>
    /// Имя <see cref="Meter"/> для метрик устойчивости межсервисных HTTP-вызовов.
    /// </summary>
    public const string MeterName = "ProductsFlow.Http.Resilience";

    private static readonly Meter ResilienceMeter = new(MeterName, "1.0.0");
    private static readonly Counter<long> TransitionsCounter = ResilienceMeter.CreateCounter<long>(
        "http.resilience.circuit_breaker.transitions",
        "{transition}",
        "Количество переходов состояний Circuit Breaker по клиентам.");
    private static readonly Counter<long> RejectedCounter = ResilienceMeter.CreateCounter<long>(
        "http.resilience.circuit_breaker.rejected",
        "{request}",
        "Количество HTTP-запросов, немедленно отклонённых разомкнутым Circuit Breaker.");
    private static readonly Counter<long> RetriesCounter = ResilienceMeter.CreateCounter<long>(
        "http.resilience.retries",
        "{retry}",
        "Количество повторных попыток HTTP-вызовов с Exponential Backoff и Jitter.");

    private readonly string clientName;
    private readonly int failureThreshold;
    private readonly TimeSpan breakDuration;
    private readonly TimeProvider clock;
    private readonly Lock sync = new();

    private CircuitBreakerState state = CircuitBreakerState.Closed;
    private int consecutiveFailures;
    private DateTimeOffset openUntilUtc;
    private bool halfOpenProbeInFlight;

    /// <summary>
    /// Создаёт экземпляр Circuit Breaker для именованного upstream-клиента.
    /// </summary>
    /// <param name="clientName">Имя клиента для тегов метрик.</param>
    /// <param name="failureThreshold">Число последовательных сбоев до размыкания.</param>
    /// <param name="breakDuration">Длительность паузы в состоянии <see cref="CircuitBreakerState.Open"/>.</param>
    /// <param name="clock">Источник времени UTC.</param>
    public ProductsFlowCircuitBreaker(
        string clientName,
        int failureThreshold = 5,
        TimeSpan? breakDuration = null,
        TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientName);
        ArgumentOutOfRangeException.ThrowIfLessThan(failureThreshold, 1);

        this.clientName = clientName;
        this.failureThreshold = failureThreshold;
        this.breakDuration = breakDuration ?? TimeSpan.FromSeconds(15);
        this.clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Текущее состояние Circuit Breaker.
    /// </summary>
    public CircuitBreakerState State
    {
        get
        {
            lock (this.sync)
            {
                return this.state;
            }
        }
    }

    /// <summary>
    /// Пытается пропустить запрос через Circuit Breaker. Возвращает <c>false</c>, если цепь разомкнута.
    /// </summary>
    /// <returns><c>true</c>, если запрос разрешён; иначе <c>false</c> (fail-fast).</returns>
    public bool TryAcquire()
    {
        lock (this.sync)
        {
            if (this.state == CircuitBreakerState.Closed)
            {
                return true;
            }

            if (this.state == CircuitBreakerState.Open)
            {
                if (this.clock.GetUtcNow() < this.openUntilUtc)
                {
                    RejectedCounter.Add(1, new TagList { { "client", this.clientName } });
                    return false;
                }

                TransitionToLocked(CircuitBreakerState.HalfOpen);
                this.halfOpenProbeInFlight = true;
                return true;
            }

            // HalfOpen: допускаем один пробный запрос за раз, остальные отклоняем до результата пробы.
            if (this.halfOpenProbeInFlight)
            {
                RejectedCounter.Add(1, new TagList { { "client", this.clientName } });
                return false;
            }

            this.halfOpenProbeInFlight = true;
            return true;
        }
    }

    /// <summary>
    /// Фиксирует успешный ответ upstream и возвращает цепь в <see cref="CircuitBreakerState.Closed"/>.
    /// </summary>
    public void RecordSuccess()
    {
        lock (this.sync)
        {
            this.consecutiveFailures = 0;
            this.halfOpenProbeInFlight = false;
            if (this.state != CircuitBreakerState.Closed)
            {
                TransitionToLocked(CircuitBreakerState.Closed);
            }
        }
    }

    /// <summary>
    /// Фиксирует временный сбой upstream и при достижении порога размыкает цепь.
    /// </summary>
    public void RecordFailure()
    {
        lock (this.sync)
        {
            this.halfOpenProbeInFlight = false;
            if (this.state == CircuitBreakerState.HalfOpen)
            {
                this.openUntilUtc = this.clock.GetUtcNow() + this.breakDuration;
                TransitionToLocked(CircuitBreakerState.Open);
                return;
            }

            this.consecutiveFailures++;
            if (this.state == CircuitBreakerState.Closed && this.consecutiveFailures >= this.failureThreshold)
            {
                this.openUntilUtc = this.clock.GetUtcNow() + this.breakDuration;
                TransitionToLocked(CircuitBreakerState.Open);
            }
        }
    }

    internal void RecordRetry(int attempt)
    {
        RetriesCounter.Add(1, new TagList
        {
            { "client", this.clientName },
            { "attempt", attempt }
        });
    }

    private void TransitionToLocked(CircuitBreakerState next)
    {
        var previous = this.state;
        this.state = next;
        TransitionsCounter.Add(1, new TagList
        {
            { "client", this.clientName },
            { "from", previous.ToString().ToLowerInvariant() },
            { "to", next.ToString().ToLowerInvariant() }
        });
    }
}
