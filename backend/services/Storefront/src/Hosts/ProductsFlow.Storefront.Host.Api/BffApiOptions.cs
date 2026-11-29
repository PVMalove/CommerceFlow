using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Storefront.Host.Api;

/// <summary>
/// Параметры публичного HTTP-хоста BFF (<c>/api/web/v1</c> и <c>/api/ios/v1</c>),
/// cookie-сессий, списка разрешённых <c>Origin</c> и лимитов одновременных запросов.
/// </summary>
public sealed class BffApiOptions
{
    /// <summary>Имя секции конфигурации HTTP-хоста BFF.</summary>
    public const string SectionName = "BffApi";

    /// <summary>HTTP-порт хоста BFF (по умолчанию 8080).</summary>
    [Range(1, 65535)]
    public int HttpPort { get; set; } = 8080;

    /// <summary>Имя защищённой cookie Web-сессии (<c>__Host-pf_session</c>).</summary>
    [Required]
    public string SessionCookieName { get; set; } = "__Host-pf_session";

    /// <summary>Время жизни Web-сессии в Redis в минутах (по умолчанию 12 часов = 720 минут).</summary>
    [Range(5, 43_200)]
    public int SessionTtlMinutes { get; set; } = 720;

    /// <summary>Время жизни одноразового OIDC state в Redis в секундах (по умолчанию 300 с).</summary>
    [Range(30, 1_800)]
    public int OidcStateTtlSeconds { get; set; } = 300;

    /// <summary>Запас до истечения access token Web-сессии, при котором запускается автоматическое обновление (секунды).</summary>
    [Range(5, 180)]
    public int SessionRefreshThresholdSeconds { get; set; } = 30;

    /// <summary>Список разрешённых Web <c>Origin</c> для проверки мутаций и <c>POST /auth/logout</c>.</summary>
    public string[] AllowedWebOrigins { get; set; } = ["https://shop.example.test"];

    /// <summary>Максимальное число одновременных запросов на чтение каталога/поиска в одном поде.</summary>
    [Range(1, 10_000)]
    public int CatalogMaxConcurrency { get; set; } = 256;

    /// <summary>Максимальное число одновременных запросов профиля/корзины/заказов в одном поде.</summary>
    [Range(1, 10_000)]
    public int CustomerMaxConcurrency { get; set; } = 128;

    /// <summary>Максимальное число одновременных запросов checkout в одном поде.</summary>
    [Range(1, 10_000)]
    public int CheckoutMaxConcurrency { get; set; } = 64;

    /// <summary>Таймаут внешнего HTTP-запроса для быстрых чтений (мс, по умолчанию 300 мс).</summary>
    [Range(50, 30_000)]
    public int FastReadRouteTimeoutMs { get; set; } = 300;

    /// <summary>Таймаут внешнего HTTP-запроса для поиска и профиля (мс, по умолчанию 450 мс).</summary>
    [Range(50, 30_000)]
    public int SearchAndProfileRouteTimeoutMs { get; set; } = 450;

    /// <summary>Таймаут внешнего HTTP-запроса для котировки, мутаций корзины и отмены (мс, по умолчанию 600 мс).</summary>
    [Range(50, 30_000)]
    public int MutationAndQuoteRouteTimeoutMs { get; set; } = 600;

    /// <summary>Таймаут внешнего HTTP-запроса для checkout (мс, по умолчанию 1000 мс).</summary>
    [Range(100, 60_000)]
    public int CheckoutRouteTimeoutMs { get; set; } = 1_000;
}
