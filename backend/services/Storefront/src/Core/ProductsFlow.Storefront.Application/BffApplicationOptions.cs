namespace ProductsFlow.Storefront.Application;

/// <summary>
/// Прикладные настройки BFF: обогащение корзины, TTL публичного кэша и доверенный идентификатор витрины.
/// </summary>
public sealed class BffApplicationOptions
{
    /// <summary>
    /// Имя секции конфигурации прикладных параметров BFF.
    /// </summary>
    public const string SectionName = "Bff";

    /// <summary>
    /// Включает опциональное обогащение <c>GET /cart</c> данными товара через <c>CatalogReadService.BatchGetCartProducts</c>.
    /// </summary>
    public bool EnableCartEnrichment { get; set; } = true;

    /// <summary>
    /// Доверенный идентификатор витрины, передаваемый во внутренний метазаголовок <c>x-catalog-tenant</c>.
    /// </summary>
    public string DefaultTenantId { get; set; } = "default";

    /// <summary>
    /// Время жизни кэша списка витрины и карточки товара в секундах (по умолчанию 30 с).
    /// </summary>
    public int CatalogCacheTtlSeconds { get; set; } = 30;

    /// <summary>
    /// Время жизни кэша первой страницы поиска в секундах (по умолчанию 10 с).
    /// </summary>
    public int SearchCacheTtlSeconds { get; set; } = 10;

    /// <summary>
    /// Максимальный джиттер TTL кэша в процентах от базового срока жизни (по умолчанию 20%).
    /// </summary>
    public int CacheJitterPercent { get; set; } = 20;

    /// <summary>
    /// Запас до истечения подписанной ссылки изображения в секундах (по умолчанию 60 с).
    /// </summary>
    public int SignedImageUrlSafetyMarginSeconds { get; set; } = 60;

    /// <summary>
    /// Имя целевой аудитории Order при обмене токена.
    /// </summary>
    public string OrderAudience { get; set; } = "order-api";

    /// <summary>
    /// Имя scope для обмена токена на Order.
    /// </summary>
    public string OrderScope { get; set; } = "order-access";

    /// <summary>
    /// Имя целевой аудитории Identity Profile при обмене токена.
    /// </summary>
    public string IdentityProfileAudience { get; set; } = "identity-profile";

    /// <summary>
    /// Имя scope для обмена токена на Identity Profile.
    /// </summary>
    public string IdentityProfileScope { get; set; } = "identity-profile";
}
