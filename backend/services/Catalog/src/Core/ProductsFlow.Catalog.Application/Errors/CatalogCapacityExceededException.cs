namespace ProductsFlow.Catalog.Application.Errors;

/// <summary>
/// Исключение исчерпания бюджета конкурентных загрузок источника (<c>OpenSearch</c>, <c>PostgreSQL Read-Model</c>
/// или fallback на primary) при отказе кэша или отставании реплики; преобразуется в управляемый HTTP <c>503 Service Unavailable</c>.
/// </summary>
/// <param name="sourceName">Имя защищённого источника (<c>opensearch</c>, <c>postgres_readmodel</c>, <c>postgres_primary_fallback</c>).</param>
/// <param name="retryAfterSeconds">Рекомендуемая задержка повтора в секундах.</param>
public sealed class CatalogCapacityExceededException(string sourceName, int retryAfterSeconds = 2)
    : Exception($"Catalog source '{sourceName}' concurrency budget is exhausted.")
{
    /// <summary>
    /// Имя защищённого источника данных.
    /// </summary>
    public string SourceName { get; } = sourceName;

    /// <summary>
    /// Рекомендуемое значение заголовка <c>Retry-After</c> в секундах.
    /// </summary>
    public int RetryAfterSeconds { get; } = Math.Max(1, retryAfterSeconds);
}
