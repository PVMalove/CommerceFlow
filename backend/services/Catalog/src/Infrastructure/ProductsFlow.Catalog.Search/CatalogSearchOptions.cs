using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Catalog.Search;

/// <summary>
/// Параметры полнотекстового поиска OpenSearch, межрепличной защиты от Cache Stampede в Redis
/// и бюджета конкурентных загрузок источника.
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
    public Uri? OpenSearchAddress { get; set; }

    /// <summary>
    /// Имя публичного alias поискового индекса товаров.
    /// </summary>
    [Required]
    public string IndexAlias { get; set; } = "catalog-products";

    /// <summary>
    /// Строка подключения Redis для кэша первой страницы поиска (без курсора); <c>null</c> отключает Redis-кэш.
    /// </summary>
    public string? RedisConnectionString { get; set; }

    /// <summary>
    /// Версия представления кэша (входит в ключ кэша для безопасной смены формата выдачи).
    /// </summary>
    [Required]
    public string CacheViewVersion { get; set; } = "v1";

    /// <summary>
    /// Базовое время жизни кэша первой страницы поиска в секундах (ограничивается <see cref="MaxVisibilityBudgetSeconds"/> и запасом подписанных URL).
    /// </summary>
    [Range(1, 3600)]
    public int FirstPageCacheTtlSeconds { get; set; } = 25;

    /// <summary>
    /// Максимальный случайный джиттер (вычитается из TTL в секундах) для предотвращения одновременного истечения популярных ключей.
    /// </summary>
    [Range(0, 300)]
    public int CacheTtlJitterSeconds { get; set; } = 5;

    /// <summary>
    /// Верхний бюджет окна видимости деактивированного товара/владельца для слоя кэша поиска в секундах (по умолчанию 30с).
    /// </summary>
    [Range(1, 3600)]
    public int MaxVisibilityBudgetSeconds { get; set; } = 30;

    /// <summary>
    /// Срок действия подписанных URL изображений в секундах; TTL кэша дополнительно ограничивается с запасом.
    /// </summary>
    [Range(10, 86400)]
    public int SignedUrlTtlSeconds { get; set; } = 300;

    /// <summary>
    /// Максимальный размер одной сериализованной записи кэша в байтах (защита памяти Redis).
    /// </summary>
    [Range(1024, 4 * 1024 * 1024)]
    public int MaxCacheEntryBytes { get; set; } = 256 * 1024;

    /// <summary>
    /// Включает межрепличную координацию промахов кэша через аренду с уникальным токеном в Redis.
    /// </summary>
    public bool EnableDistributedLease { get; set; } = true;

    /// <summary>
    /// Срок аренды ключа в Redis на время загрузки из OpenSearch (миллисекунды).
    /// </summary>
    [Range(100, 60_000)]
    public int LeaseDurationMs { get; set; } = 3000;

    /// <summary>
    /// Максимальное время ожидания ведомой реплики, пока лидер наполняет кэш (миллисекунды).
    /// </summary>
    [Range(50, 30_000)]
    public int FollowerWaitDeadlineMs { get; set; } = 1500;

    /// <summary>
    /// Базовый шаг опроса кэша ведомой репликой (миллисекунды, применяется со случайным джиттером).
    /// </summary>
    [Range(5, 2000)]
    public int FollowerPollIntervalMs { get; set; } = 40;

    /// <summary>
    /// Таймаут HTTP-запросов к кластеру OpenSearch в секундах (отдельный дедлайн загрузки источника).
    /// </summary>
    [Range(1, 60)]
    public int RequestTimeoutSeconds { get; set; } = 5;

    /// <summary>
    /// Выделенный бюджет конкурентных загрузок OpenSearch на один экземпляр API (при исчерпании — управляемый <c>503</c>).
    /// </summary>
    [Range(1, 1024)]
    public int MaxConcurrentOpenSearchLoads { get; set; } = 64;

    /// <summary>
    /// Время ожидания слота в бюджете конкурентных загрузок OpenSearch перед отказом <c>503</c> (миллисекунды).
    /// </summary>
    [Range(10, 10_000)]
    public int ConcurrencyWaitTimeoutMs { get; set; } = 250;

    /// <summary>
    /// Вычисляет эффективный TTL записи кэша с джиттером в пределах бюджета видимости и запаса подписанных URL.
    /// </summary>
    /// <returns>Ограниченный срок жизни записи кэша.</returns>
    public TimeSpan ComputeEffectiveTtl()
    {
        var signedUrlCap = Math.Max(1, this.SignedUrlTtlSeconds - Math.Min(30, this.SignedUrlTtlSeconds / 2));
        var upperSeconds = Math.Min(this.FirstPageCacheTtlSeconds, Math.Min(this.MaxVisibilityBudgetSeconds, signedUrlCap));
        upperSeconds = Math.Max(1, upperSeconds);

        var maxJitter = Math.Min(this.CacheTtlJitterSeconds, Math.Max(0, upperSeconds - 1));
        var jitterMs = maxJitter > 0 ? Random.Shared.Next(0, maxJitter * 1000 + 1) : 0;
        var effectiveMs = Math.Max(1000, upperSeconds * 1000 - jitterMs);
        return TimeSpan.FromMilliseconds(effectiveMs);
    }
}
