using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Order.CatalogClient;

/// <summary>
/// Параметры HTTP-клиента сервиса Catalog для получения авторитетных цен при оформлении заказа.
/// </summary>
public sealed class OrderCatalogClientOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "OrderCatalogClient";

    /// <summary>
    /// Базовый абсолютный HTTP(S)-адрес сервиса Catalog без учётных данных, query и fragment.
    /// </summary>
    [Required]
    public Uri? BaseAddress
    {
        get;
        set;
    }

    /// <summary>
    /// Общий таймаут ожидания заголовков и тела ответа Catalog в секундах.
    /// </summary>
    [Range(1, 60)]
    public int TimeoutSeconds
    {
        get;
        set;
    } = 5;

    /// <summary>
    /// Максимально допустимый размер тела ответа Catalog в байтах (защита от чрезмерных аллокаций).
    /// </summary>
    [Range(1024, 1024 * 1024)]
    public int MaxResponseContentBufferBytes
    {
        get;
        set;
    } = 64 * 1024;

    /// <summary>
    /// Максимальное время жизни TCP-соединения в пуле <see cref="System.Net.Http.SocketsHttpHandler"/> в секундах.
    /// </summary>
    [Range(10, 3600)]
    public int PooledConnectionLifetimeSeconds
    {
        get;
        set;
    } = 120;
}
