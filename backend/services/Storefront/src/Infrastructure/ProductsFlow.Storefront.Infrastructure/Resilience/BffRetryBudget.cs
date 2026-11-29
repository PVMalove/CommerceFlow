namespace ProductsFlow.Storefront.Infrastructure.Resilience;

/// <summary>
/// Потокобезопасный скользящий бюджет повторов для идемпотентных gRPC-чтений BFF (по умолчанию не более 5% от базовых запросов).
/// Мутации (корзина, checkout, отмена) бюджет не используют и не повторяются автоматически.
/// </summary>
public sealed class BffRetryBudget
{
    private readonly double maxRetryRatio;
    private readonly int minRequests;
    private readonly TimeSpan window;
    private readonly TimeProvider clock;
    private readonly Lock sync = new();
    private readonly Queue<long> requestTimestampsMs = new();
    private readonly Queue<long> retryTimestampsMs = new();

    /// <summary>
    /// Создаёт бюджет повторов с заданной долей повторов и окном учёта.
    /// </summary>
    public BffRetryBudget(
        double maxRetryRatio = 0.05,
        int minRequests = 20,
        TimeSpan? window = null,
        TimeProvider? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxRetryRatio);
        ArgumentOutOfRangeException.ThrowIfLessThan(minRequests, 1);

        this.maxRetryRatio = maxRetryRatio;
        this.minRequests = minRequests;
        this.window = window ?? TimeSpan.FromSeconds(10);
        this.clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Регистрирует первичный вызов чтения в скользящем окне.
    /// </summary>
    public void RecordRequest()
    {
        var nowMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
        lock (sync)
        {
            PruneLocked(nowMs);
            requestTimestampsMs.Enqueue(nowMs);
        }
    }

    /// <summary>
    /// Пытается списать одну повторную попытку чтения в пределах допустимого бюджета.
    /// </summary>
    /// <returns><c>true</c>, если повтор разрешён; <c>false</c>, если бюджет исчерпан.</returns>
    public bool TryConsumeRetry()
    {
        if (maxRetryRatio <= 0)
        {
            return false;
        }

        var nowMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
        lock (sync)
        {
            PruneLocked(nowMs);
            var denominator = Math.Max(requestTimestampsMs.Count, minRequests);
            var maxRetriesAllowed = (int)Math.Floor(denominator * maxRetryRatio);
            if (maxRetriesAllowed < 1 && maxRetryRatio > 0 && requestTimestampsMs.Count >= minRequests)
            {
                maxRetriesAllowed = 1;
            }

            if (retryTimestampsMs.Count >= maxRetriesAllowed)
            {
                return false;
            }

            retryTimestampsMs.Enqueue(nowMs);
            return true;
        }
    }

    private void PruneLocked(long nowMs)
    {
        var cutoff = nowMs - (long)window.TotalMilliseconds;
        while (requestTimestampsMs.Count > 0 && requestTimestampsMs.Peek() < cutoff)
        {
            requestTimestampsMs.Dequeue();
        }

        while (retryTimestampsMs.Count > 0 && retryTimestampsMs.Peek() < cutoff)
        {
            retryTimestampsMs.Dequeue();
        }
    }
}
