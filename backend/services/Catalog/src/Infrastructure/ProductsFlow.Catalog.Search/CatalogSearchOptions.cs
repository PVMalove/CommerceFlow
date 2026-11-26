using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Catalog.Search;

/// <summary>
/// Параметры полнотекстового поиска OpenSearch и кэширования первой страницы в Redis.
/// </summary>
public sealed class CatalogSearchOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "CatalogSearch";

    /// <summary>
    /// Базовый URL кластера OpenSearch.
    /// </summary>
    [Required]
    public Uri? OpenSearchAddress
    {
        get;
        set;
    }

    /// <summary>
    /// Имя публичного alias поискового индекса товаров.
    /// </summary>
    [Required]
    public string IndexAlias
    {
        get;
        set;
    } = "catalog-products";

    /// <summary>
    /// Строка подключения Redis для кэша первой страницы поиска (без курсора); <c>null</c> отключает Redis-кэш.
    /// </summary>
    public string? RedisConnectionString
    {
        get;
        set;
    }

    /// <summary>
    /// Время жизни кэша первой страницы поиска в секундах (контракт issue #293: 60 секунд).
    /// </summary>
    [Range(1, 3600)]
    public int FirstPageCacheTtlSeconds
    {
        get;
        set;
    } = 60;

    /// <summary>
    /// Таймаут HTTP-запросов к кластеру OpenSearch в секундах.
    /// </summary>
    [Range(1, 60)]
    public int RequestTimeoutSeconds
    {
        get;
        set;
    } = 5;
}
