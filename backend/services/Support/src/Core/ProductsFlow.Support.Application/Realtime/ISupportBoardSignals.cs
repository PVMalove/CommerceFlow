namespace ProductsFlow.Support.Application.Realtime;

/// <summary>
/// Открывает подписку на обновление операторской доски.
/// </summary>
public interface ISupportBoardSignals
{
    /// <summary>Открывает подписку либо возвращает <c>null</c> при недоступности транспорта.</summary>
    Task<ISupportBoardSubscription?> SubscribeAsync();
}
