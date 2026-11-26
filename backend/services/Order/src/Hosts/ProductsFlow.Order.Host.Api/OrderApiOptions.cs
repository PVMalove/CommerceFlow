using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Order.Host.Api;

/// <summary>
/// Параметры HTTP-хоста <c>ProductsFlow.Order.Host.Api</c>: порт Kestrel и режим проверки токенов Identity.
/// </summary>
public sealed class OrderApiOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "OrderApi";

    /// <summary>
    /// Порт Kestrel HTTP/1.1 для REST API, проб готовности и метрик.
    /// </summary>
    [Range(1, 65535)]
    public int HttpPort
    {
        get;
        set;
    } = 8080;

    /// <summary>
    /// Признак использования legacy-проверки JWKS вместо строгого режима Keycloak realm.
    /// </summary>
    public bool AllowLegacyIdentityTokens
    {
        get;
        set;
    }

    /// <summary>
    /// Разрешать ли loopback HTTP для локального Keycloak при разработке и тестировании.
    /// </summary>
    public bool AllowLoopbackHttp
    {
        get;
        set;
    }
}
