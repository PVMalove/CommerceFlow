namespace ProductsFlow.Identity.Keycloak;

/// <summary>Доверенный realm и отдельный service account для административного отзыва, включения и сверки Keycloak.</summary>
public sealed class KeycloakRevocationOptions
{
    /// <summary>Имя секции конфигурации по умолчанию.</summary>
    public const string SectionName = "Keycloak";

    /// <summary>Точный HTTPS issuer с путём <c>/realms/{realm}</c>.</summary>
    public string Authority { get; set; } = string.Empty;

    /// <summary>Конфиденциальный клиент административного отзыва.</summary>
    public string RevocationClientId { get; set; } = "identity-revocation";

    /// <summary>Секрет клиента из окружения воркера Keycloak (никогда не логируется).</summary>
    public string RevocationClientSecret { get; set; } = string.Empty;
}
