using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Catalog.ReadModel.Postgres.Caching;

/// <summary>
/// Параметры распределённого Redis-кэша публичных карточек и первой страницы витрины PostgreSQL Read-Model
/// с защитой от Cache Stampede и отдельным бюджетом конкурентных загрузок PostgreSQL.
/// </summary>
public sealed class CatalogReadModelCacheOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "CatalogReadModelCache";

    /// <summary>
    /// Включает Redis-кэширование публичных карточек и первой страницы списка PostgreSQL Read-Model.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Версия представления кэша (входит в канонический ключ).
    /// </summary>
    [Required]
    public string ViewVersion { get; set; } = "v1";

    /// <summary>
    /// Базовый TTL кэша карточки товара в секундах (ограничивается <see cref="MaxVisibilityBudgetSeconds"/> и запасом подписанных URL).
    /// </summary>
    [Range(1, 3600)]
    public int CardTtlSeconds { get; set; } = 20;

    /// <summary>
    /// Базовый TTL кэша первой страницы публичной витрины в секундах.
    /// </summary>
    [Range(1, 3600)]
    public int FirstPageListTtlSeconds { get; set; } = 15;

    /// <summary>
    /// Случайный джиттер TTL в секундах (вычитается из базового TTL).
    /// </summary>
    [Range(0, 300)]
    public int TtlJitterSeconds { get; set; } = 4;

    /// <summary>
    /// Верхний бюджет окна видимости деактивированного товара/владельца для кэша витрины (по умолчанию 30с).
    /// </summary>
    [Range(1, 3600)]
    public int MaxVisibilityBudgetSeconds { get; set; } = 30;

    /// <summary>
    /// Срок действия подписанных URL изображений в секундах (TTL кэша дополнительно ограничивается с запасом).
    /// </summary>
    [Range(10, 86400)]
    public int SignedUrlTtlSeconds { get; set; } = 300;

    /// <summary>
    /// Максимальный размер одной сериализованной записи кэша в байтах.
    /// </summary>
    [Range(1024, 4 * 1024 * 1024)]
    public int MaxCacheEntryBytes { get; set; } = 256 * 1024;

    /// <summary>
    /// Срок аренды ключа в Redis при промахе кэша (миллисекунды).
    /// </summary>
    [Range(100, 60_000)]
    public int LeaseDurationMs { get; set; } = 3000;

    /// <summary>
    /// Дедлайн ожидания ведомой реплики (миллисекунды).
    /// </summary>
    [Range(50, 30_000)]
    public int FollowerWaitDeadlineMs { get; set; } = 1500;

    /// <summary>
    /// Базовый шаг опроса кэша ведомой репликой (миллисекунды).
    /// </summary>
    [Range(5, 2000)]
    public int FollowerPollIntervalMs { get; set; } = 40;

    /// <summary>
    /// Отдельный дедлайн загрузки источника PostgreSQL при наполнении кэша (секунды).
    /// </summary>
    [Range(1, 60)]
    public int SourceLoadTimeoutSeconds { get; set; } = 5;

    /// <summary>
    /// Выделенный бюджет конкурентных загрузок PostgreSQL Read-Model при промахах/отказе кэша.
    /// </summary>
    [Range(1, 1024)]
    public int MaxConcurrentPostgresLoads { get; set; } = 64;

    /// <summary>
    /// Время ожидания слота в бюджете конкурентных загрузок PostgreSQL перед управляемым <c>503</c> (миллисекунды).
    /// </summary>
    [Range(10, 10_000)]
    public int ConcurrencyWaitTimeoutMs { get; set; } = 250;

    /// <summary>
    /// Вычисляет ограниченный TTL с джиттером в пределах бюджета видимости и запаса подписанных URL.
    /// </summary>
    /// <param name="baseSeconds">Базовый TTL операции (карточка или список).</param>
    /// <returns>Эффективный срок жизни записи кэша.</returns>
    public TimeSpan ComputeEffectiveTtl(int baseSeconds)
    {
        var signedUrlCap = Math.Max(1, this.SignedUrlTtlSeconds - Math.Min(30, this.SignedUrlTtlSeconds / 2));
        var upperSeconds = Math.Min(baseSeconds, Math.Min(this.MaxVisibilityBudgetSeconds, signedUrlCap));
        upperSeconds = Math.Max(1, upperSeconds);

        var maxJitter = Math.Min(this.TtlJitterSeconds, Math.Max(0, upperSeconds - 1));
        var jitterMs = maxJitter > 0 ? Random.Shared.Next(0, maxJitter * 1000 + 1) : 0;
        var effectiveMs = Math.Max(1000, upperSeconds * 1000 - jitterMs);
        return TimeSpan.FromMilliseconds(effectiveMs);
    }
}
