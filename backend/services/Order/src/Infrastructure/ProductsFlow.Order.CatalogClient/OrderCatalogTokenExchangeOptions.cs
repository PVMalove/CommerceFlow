using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Order.CatalogClient;

/// <summary>
/// Параметры Keycloak Standard Token Exchange V2 (<c>order-api</c> → <c>checkout-quote</c> / <c>aud=catalog-checkout</c>)
/// для изоляции аудиторий между Order и Catalog (<c>bff-spec.md</c> §9).
/// </summary>
public sealed class OrderCatalogTokenExchangeOptions
{
    /// <summary>Имя секции конфигурации Token Exchange клиента Catalog в Order.</summary>
    public const string SectionName = "OrderCatalogClient:TokenExchange";

    /// <summary>Включает обмен токена перед вызовом котировок Catalog (<c>false</c> сохраняет прямой проброс bearer-токена).</summary>
    public bool Enabled { get; set; }

    /// <summary>Базовый URL realm Keycloak (если не задан, используется <c>Keycloak:Authority</c>).</summary>
    public string? Authority { get; set; }

    /// <summary>Идентификатор конфиденциального клиента Order в Keycloak (<c>order-api</c>).</summary>
    [Required]
    public string ClientId { get; set; } = "order-api";

    /// <summary>Секрет клиента <c>order-api</c> для Token Exchange V2.</summary>
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>Целевая аудитория делегированного токена котировок (<c>catalog-checkout</c>).</summary>
    [Required]
    public string TargetAudience { get; set; } = "catalog-checkout";

    /// <summary>Целевой scope обмена токена (<c>checkout-quote</c>).</summary>
    [Required]
    public string TargetScope { get; set; } = "checkout-quote";

    /// <summary>Таймаут HTTP-запроса к Keycloak в секундах.</summary>
    [Range(1, 30)]
    public int TimeoutSeconds { get; set; } = 3;

    /// <summary>Запас до истечения кэшированного делегированного токена в секундах.</summary>
    [Range(1, 120)]
    public int CacheSafetySkewSeconds { get; set; } = 15;
}
