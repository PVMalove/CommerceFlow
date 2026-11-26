namespace ProductsFlow.Security.Identity.Configuration;

/// <summary>
/// Параметры доверенного Identity и обновления его публичных ключей.
/// </summary>
public sealed class IdentityTokenOptions
{
    /// <summary>
    /// Абсолютный HTTP(S)-адрес Identity без учётных данных, query и fragment.
    /// </summary>
    public Uri? BaseAddress
    {
        get;
        set;
    }

    /// <summary>Проверять метаданные OIDC и профиль access token Keycloak.</summary>
    public bool UseKeycloak
    {
        get;
        set;
    }

    /// <summary>Допускает HTTP только на loopback в тестовых хостах.</summary>
    public bool AllowLoopbackHttp
    {
        get;
        set;
    }

    /// <summary>
    /// Ожидаемый издатель токена; по умолчанию соответствует Python Identity.
    /// </summary>
    public string Issuer
    {
        get;
        set;
    } = "identity-service";

    /// <summary>
    /// Ожидаемая аудитория; <c>null</c> допускает только токены без <c>aud</c>, как в исходной Identity.
    /// </summary>
    public string? Audience
    {
        get;
        set;
    }

    /// <summary>
    /// Срок использования загруженных ключей; по умолчанию десять минут.
    /// </summary>
    public TimeSpan CacheLifetime
    {
        get;
        set;
    } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Минимальный интервал внеочередных обновлений из-за неизвестного <c>kid</c>; по умолчанию одна минута.
    /// </summary>
    public TimeSpan UnknownKeyRefreshInterval
    {
        get;
        set;
    } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Пауза после неудачной загрузки ключей; по умолчанию пять секунд.
    /// </summary>
    public TimeSpan FailureBackoff
    {
        get;
        set;
    } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Общий таймаут получения JWKS, включая тело ответа; по умолчанию пять секунд.
    /// </summary>
    public TimeSpan RequestTimeout
    {
        get;
        set;
    } = TimeSpan.FromSeconds(5);
}
