namespace ProductsFlow.Identity.Infrastructure.Keycloak;

/// <summary>Доверенный realm и отдельный service account для административного отзыва сессий.</summary>
public sealed class KeycloakRevocationOptions
{
    /// <summary>Точный issuer с путём /realms/{realm}.</summary>
    public string Authority
    {
        get;
        set;
    } = "";

    /// <summary>Конфиденциальный клиент административного отзыва.</summary>
    public string RevocationClientId
    {
        get;
        set;
    } = "identity-revocation";

    /// <summary>Секрет клиента из окружения worker.</summary>
    public string RevocationClientSecret
    {
        get;
        set;
    } = "";
}
