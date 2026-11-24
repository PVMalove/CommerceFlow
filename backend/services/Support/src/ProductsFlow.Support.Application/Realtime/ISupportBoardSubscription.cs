namespace ProductsFlow.Support.Application.Realtime;

/// <summary>
/// Представляет подключённый поток сигналов доски.
/// </summary>
public interface ISupportBoardSubscription : IAsyncDisposable
{
    /// <summary>
    /// Ожидает новый сигнал, объединяя всплески обновлений.
    /// </summary>
    ValueTask<bool> ReadAsync(CancellationToken cancellationToken);
}
