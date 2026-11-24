using System.Collections.Concurrent;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Search;

/// <summary>
/// Singleton-координатор защиты от Cache Stampede (Single-Flight Coalescing):
/// гарантирует, что при одновременном промахе кэша по одному горячему ключу
/// в OpenSearch уходит только один запрос, а остальные конкурентные потоки ждут его результат.
/// </summary>
public sealed class SearchSingleFlightCoordinator
{
    private readonly ConcurrentDictionary<string, Lazy<Task<Page<ProductView>>>> inFlight = new(StringComparer.Ordinal);

    /// <summary>
    /// Выполняет <paramref name="factory"/> не более одного раза одновременно для заданного ключа кэша.
    /// </summary>
    /// <param name="key">Канонический ключ кэша.</param>
    /// <param name="factory">Фабрика загрузки страницы из OpenSearch и записи в кэш.</param>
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

        try
        {
            return await lazy.Value.WaitAsync(cancellationToken);
        }
        finally
        {
            this.inFlight.TryRemove(new KeyValuePair<string, Lazy<Task<Page<ProductView>>>>(key, lazy));
        }
    }
}
