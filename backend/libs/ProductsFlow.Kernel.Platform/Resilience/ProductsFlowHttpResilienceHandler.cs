using System.Net;

namespace ProductsFlow.Kernel.Platform.Resilience;

/// <summary>
/// Единый <see cref="DelegatingHandler"/> устойчивости платформы ProductsFlow:
/// защищает межсервисные HTTP-клиенты с помощью <see cref="ProductsFlowCircuitBreaker"/>
/// и повторных попыток с Exponential Backoff + Full Jitter на временные сбои (<c>5xx</c>, <c>408</c>, <c>429</c>, сетевые ошибки).
/// </summary>
public sealed class ProductsFlowHttpResilienceHandler : DelegatingHandler
{
    private readonly ProductsFlowCircuitBreaker circuitBreaker;
    private readonly ProductsFlowHttpResilienceOptions options;
    private readonly TimeProvider clock;

    /// <summary>
    /// Создаёт обработчик устойчивости с общим экземпляром <see cref="ProductsFlowCircuitBreaker"/>.
    /// </summary>
    /// <param name="circuitBreaker">Общий на клиент экземпляр Circuit Breaker.</param>
    /// <param name="options">Параметры повторов и размыкания цепи.</param>
    /// <param name="clock">Источник времени для задержек backoff.</param>
    public ProductsFlowHttpResilienceHandler(
        ProductsFlowCircuitBreaker circuitBreaker,
        ProductsFlowHttpResilienceOptions? options = null,
        TimeProvider? clock = null)
    {
        this.circuitBreaker = circuitBreaker ?? throw new ArgumentNullException(nameof(circuitBreaker));
        this.options = options ?? new ProductsFlowHttpResilienceOptions();
        this.clock = clock ?? TimeProvider.System;
    }

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!this.options.Enabled)
        {
            return await base.SendAsync(request, cancellationToken);
        }

        var canRetry = this.options.MaxRetries > 0
                       && CanRetryRequest(request, this.options.RetryOnlyIdempotentMethods);
        var maxAttempts = canRetry ? this.options.MaxRetries + 1 : 1;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!this.circuitBreaker.TryAcquire())
            {
                throw new HttpRequestException(
                    "Circuit breaker is open for upstream HTTP client.",
                    inner: null,
                    statusCode: HttpStatusCode.ServiceUnavailable);
            }

            try
            {
                var response = await base.SendAsync(request, cancellationToken);
                if (!IsTransientStatus(response.StatusCode))
                {
                    this.circuitBreaker.RecordSuccess();
                    return response;
                }

                this.circuitBreaker.RecordFailure();

                if (attempt == maxAttempts)
                {
                    return response;
                }

                var retryDelay = ComputeDelay(attempt, response.Headers.RetryAfter?.Delta);
                response.Dispose();
                this.circuitBreaker.RecordRetry(attempt);
                await Task.Delay(retryDelay, this.clock, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException)
            {
                this.circuitBreaker.RecordFailure();

                if (attempt == maxAttempts)
                {
                    throw;
                }

                var retryDelay = ComputeDelay(attempt, retryAfter: null);
                this.circuitBreaker.RecordRetry(attempt);
                await Task.Delay(retryDelay, this.clock, cancellationToken);
            }
        }

        throw new HttpRequestException("Upstream HTTP request exhausted resilience retries.");
    }

    internal TimeSpan ComputeDelay(int attempt, TimeSpan? retryAfter)
    {
        var maxMs = Math.Max(this.options.BaseRetryDelayMs, this.options.MaxRetryDelayMs);
        if (retryAfter is { } hinted && hinted > TimeSpan.Zero)
        {
            return TimeSpan.FromMilliseconds(Math.Min(hinted.TotalMilliseconds, maxMs));
        }

        var exponentialMs = this.options.BaseRetryDelayMs * Math.Pow(2, Math.Clamp(attempt - 1, 0, 10));
        var cappedMs = Math.Min(exponentialMs, maxMs);
        var jitteredMs = Math.Max(1d, Random.Shared.NextDouble() * cappedMs);
        return TimeSpan.FromMilliseconds(jitteredMs);
    }

    private static bool CanRetryRequest(HttpRequestMessage request, bool retryOnlyIdempotentMethods)
    {
        if (request.Content is not null)
        {
            // Потоковый или одноразовый HttpContent небезопасно переотправлять без явного буферирования.
            return false;
        }

        if (!retryOnlyIdempotentMethods)
        {
            return true;
        }

        return request.Method == HttpMethod.Get
               || request.Method == HttpMethod.Head
               || request.Method == HttpMethod.Options
               || request.Method == HttpMethod.Put
               || request.Method == HttpMethod.Delete;
    }

    private static bool IsTransientStatus(HttpStatusCode statusCode) =>
        statusCode == HttpStatusCode.RequestTimeout
        || statusCode == HttpStatusCode.TooManyRequests
        || (int)statusCode >= 500;
}
