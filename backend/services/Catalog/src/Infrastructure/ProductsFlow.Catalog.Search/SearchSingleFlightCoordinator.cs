using System.Collections.Concurrent;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Search;

/// <summary>
/// Singleton-координатор защиты от Cache Stampede:
/// 1) локальный Single-Flight Coalescing внутри реплики (<see cref="ConcurrentDictionary{TKey, TValue}"/> + <see cref="Lazy{T}"/>);
/// 2) выделенный семафорный бюджет конкурентных загрузок OpenSearch с управляемым отказом <see cref="CatalogCapacityExceededException"/> (<c>503</c>).
/// </summary>
public sealed class SearchSingleFlightCoordinator : IDisposable
{
    private readonly ConcurrentDictionary<string, Lazy<Task<Page<ProductView>>>> inFlight = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim openSearchBudget;

    /// <summary>
    /// Создаёт координатор с бюджетом конкурентных загрузок OpenSearch.
    /// </summary>
    /// <param name="maxConcurrentLoads">Максимальное число одновременных обращений к OpenSearch.</param>
    public SearchSingleFlightCoordinator(int maxConcurrentLoads = 64)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrentLoads, 1);
        this.openSearchBudget = new SemaphoreSlim(maxConcurrentLoads, maxConcurrentLoads);
    }

    /// <summary>
    /// Выполняет <paramref name="factory"/> не более одного раза одновременно для заданного ключа кэша на текущей реплике.
    /// Отмена токена вызывающего запроса снимает только его ожидание и не прерывает общую загрузку лидера.
    /// </summary>
    /// <param name="key">Канонический ключ кэша.</param>
    /// <param name="factory">Фабрика загрузки страницы и наполнения кэша.</param>
    /// <param name="cancellationToken">Токен отмены ожидания конкретного вызывающего потока.</param>
    /// <returns>Загруженная страница результатов поиска.</returns>
    public async Task<Page<ProductView>> RunAsync(
        string key,
        Func<Task<Page<ProductView>>> factory,
        CancellationToken cancellationToken)
    {
        var lazy = this.inFlight.GetOrAdd(
            key,
            _ => new Lazy<Task<Page<ProductView>>>(factory, LazyThreadSafetyMode.ExecutionAndPublication));

        var task = lazy.Value;
        _ = task.ContinueWith(
            static (_, state) =>
            {
                var (dict, k, entry) = ((ConcurrentDictionary<string, Lazy<Task<Page<ProductView>>>>, string, Lazy<Task<Page<ProductView>>>))state!;
                dict.TryRemove(new KeyValuePair<string, Lazy<Task<Page<ProductView>>>>(k, entry));
            },
            (this.inFlight, key, lazy),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        return await task.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Выполняет обращение к OpenSearch в рамках выделенного бюджета конкурентности;
    /// при исчерпании слотов в пределах <paramref name="waitTimeout"/> бросает <see cref="CatalogCapacityExceededException"/>.
    /// </summary>
    /// <param name="action">Операция загрузки из OpenSearch.</param>
    /// <param name="waitTimeout">Максимальное ожидание свободного слота.</param>
    /// <param name="cancellationToken">Токен отмены ожидания.</param>
    /// <returns>Результат загрузки из OpenSearch.</returns>
    public async Task<Page<ProductView>> ExecuteWithinBudgetAsync(
        Func<CancellationToken, Task<Page<ProductView>>> action,
        TimeSpan waitTimeout,
        CancellationToken cancellationToken)
    {
        if (!await this.openSearchBudget.WaitAsync(waitTimeout, cancellationToken))
        {
            throw new CatalogCapacityExceededException("opensearch");
        }

        try
        {
            return await action(cancellationToken);
        }
        finally
        {
            this.openSearchBudget.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        this.openSearchBudget.Dispose();
    }
}
