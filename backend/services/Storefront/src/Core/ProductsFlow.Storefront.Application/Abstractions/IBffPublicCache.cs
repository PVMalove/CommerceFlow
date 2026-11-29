namespace ProductsFlow.Storefront.Application.Abstractions;

/// <summary>
/// Публичный кэш витрины и первой страницы поиска (Redis + Single-Flight, строго fail-open).
/// Сбой кэша никогда не прерывает обслуживание клиента — запрос уходит напрямую в Catalog.
/// </summary>
public interface IBffPublicCache
{
    /// <summary>
    /// Возвращает закэшированный результат по ключу либо выполняет <paramref name="factory"/> под Single-Flight защитой
    /// и кэширует значение на возвращённый TTL (если он больше <see cref="TimeSpan.Zero"/>).
    /// </summary>
    Task<BffOutcome<T>> GetOrCreateAsync<T>(
        string cacheKey,
        Func<CancellationToken, Task<(BffOutcome<T> Outcome, TimeSpan? Ttl)>> factory,
        CancellationToken cancellationToken);
}
