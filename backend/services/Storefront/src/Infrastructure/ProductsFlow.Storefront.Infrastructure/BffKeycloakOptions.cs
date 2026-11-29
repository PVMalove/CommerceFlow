using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Storefront.Infrastructure;

/// <summary>
/// Параметры интеграции BFF с Keycloak: проверка токенов, Web OIDC Authorization Code + PKCE S256 и Standard Token Exchange V2.
/// </summary>
public sealed class BffKeycloakOptions
{
    /// <summary>Имя секции конфигурации Keycloak для BFF.</summary>
    public const string SectionName = "BffKeycloak";

    /// <summary>Внутренний адрес realm Keycloak (например <c>http://keycloak:8080/realms/productsflow</c>).</summary>
    [Required]
    public string Authority { get; set; } = "https://sso.example.test/realms/productsflow";

    /// <summary>Публичный браузерный адрес realm Keycloak для редиректов входа (по умолчанию совпадает с <see cref="Authority"/>).</summary>
    public string? PublicAuthority { get; set; }

    /// <summary>Ожидаемая аудитория входящих токенов покупателей (<c>productsflow-bff</c>).</summary>
    [Required]
    public string BffAudience { get; set; } = "productsflow-bff";

    /// <summary>Ожидаемый <c>azp</c> iOS-клиента (<c>productsflow-ios</c>).</summary>
    [Required]
    public string IosAuthorizedParty { get; set; } = "productsflow-ios";

    /// <summary>Идентификатор конфиденциального Web-клиента (<c>productsflow-web</c>).</summary>
    [Required]
    public string WebClientId { get; set; } = "productsflow-web";

    /// <summary>Секрет Web-клиента для обмена authorization code.</summary>
    public string WebClientSecret { get; set; } = string.Empty;

    /// <summary>Публичный <c>redirect_uri</c> Web-канала (например <c>https://shop.example/api/web/v1/auth/callback</c>).</summary>
    [Required]
    public string WebRedirectUri { get; set; } = "https://shop.example.test/api/web/v1/auth/callback";

    /// <summary>Идентификатор конфиденциального клиента BFF для Token Exchange V2 (<c>productsflow-bff</c>).</summary>
    [Required]
    public string BffClientId { get; set; } = "productsflow-bff";

    /// <summary>Секрет клиента <c>productsflow-bff</c> для Token Exchange V2.</summary>
    public string BffClientSecret { get; set; } = string.Empty;

    /// <summary>Таймаут HTTP-запросов к Keycloak (токен-обмен и OIDC), мс.</summary>
    [Range(100, 15_000)]
    public int HttpTimeoutMs { get; set; } = 2_000;

    /// <summary>Запас до истечения кэшированного делегированного токена в секундах.</summary>
    [Range(1, 120)]
    public int TokenCacheSafetySkewSeconds { get; set; } = 15;

    /// <summary>Допускать loopback HTTP для локальных/интеграционных тестов.</summary>
    public bool AllowLoopbackHttp { get; set; }
}
