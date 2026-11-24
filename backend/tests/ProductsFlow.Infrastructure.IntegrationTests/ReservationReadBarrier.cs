namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Синхронизирует две попытки после чтения отсутствующего резерва, гарантируя проверку конкурентной вставки.
/// </summary>
internal sealed class ReservationReadBarrier
{
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int arrivals;

    internal async Task WaitAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref this.arrivals) == 2)
        {
            this.ready.TrySetResult();
        }

        await this.ready.Task.WaitAsync(cancellationToken);
    }
}
