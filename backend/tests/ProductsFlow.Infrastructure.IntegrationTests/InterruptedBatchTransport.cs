using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Подтверждает первую отправку и блокирует вторую до отмены, проверяя откат пакета после частичной доставки.
/// </summary>
internal sealed class InterruptedBatchTransport : IOutboxTransport
{
    private int calls;
    private readonly TaskCompletionSource blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Завершается при начале второй отправки после подтверждения первой.
    /// </summary>
    public Task Blocked => this.blocked.Task;

    /// <inheritdoc />
    public async Task<bool> PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref this.calls) == 1) { return true; }
        this.blocked.TrySetResult();
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return false;
    }
}
