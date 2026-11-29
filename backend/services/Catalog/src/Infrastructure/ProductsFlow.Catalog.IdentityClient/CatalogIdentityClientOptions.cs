using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Catalog.IdentityClient;

/// <summary>
/// Параметры HTTP-клиента доверенного сервиса Identity для проверки актуальных полномочий пользователя.
/// </summary>
public sealed class CatalogIdentityClientOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "Identity";

    /// <summary>
    /// Базовый абсолютный HTTP(S)-адрес сервиса Identity без учётных данных, query и fragment.
    /// </summary>
    [Required]
    public Uri? BaseAddress
    {
        get;
        set;
    }

    /// <summary>
    /// Общий таймаут ожидания заголовков и тела ответа Identity в секундах.
    /// </summary>
    [Range(1, 60)]
    public int TimeoutSeconds
    {
        get;
        set;
    } = 5;

    /// <summary>
    /// Максимально допустимый размер тела ответа Identity в байтах (защита от OOM и аллокаций в LOH ≥ 85 КБ).
    /// </summary>
    [Range(1024, 1024 * 1024)]
    public int MaxResponseContentBufferBytes
    {
        get;
        set;
    } = 64 * 1024;

    /// <summary>
    /// Максимальное время жизни TCP-соединения в пуле <see cref="System.Net.Http.SocketsHttpHandler"/> в секундах.
    /// Обновляет DNS при rolling-update подов <c>identity-service</c> в Kubernetes без исчерпания сокетов.
    /// </summary>
    [Range(10, 3600)]
    public int PooledConnectionLifetimeSeconds
    {
        get;
        set;
    } = 120;

    /// <summary>
    /// Время жизни короткоживущего Single-Flight кэша профилей Identity в секундах (<c>0</c> отключает кэш).
    /// </summary>
    [Range(0, 300)]
    public int CacheTtlSeconds
    {
        get;
        set;
    } = 15;

    /// <summary>
    /// Максимальное число кэшируемых профилей в памяти пода (защита от неограниченного роста кучи).
    /// </summary>
    [Range(64, 100_000)]
    public int CacheMaxEntries
    {
        get;
        set;
    } = 4096;
}
