using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Observability.Hardening;

/// <summary>
/// Параметры защиты веб-периметра и оптимизации трафика всех <c>Host.Api</c>:
/// сжатие ответов (Brotli + Gzip) и защита от всплесков (Rate Limiting).
/// </summary>
public sealed class ProductsFlowWebHardeningOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "WebHardening";

    /// <summary>
    /// Включает автоматическое сжатие HTTP-ответов (Brotli и Gzip) для JSON/текстовых MIME-типов.
    /// </summary>
    public bool EnableResponseCompression { get; set; } = true;

    /// <summary>
    /// Включает глобальный per-IP Rate Limiter для прикладных маршрутов (зонды <c>/health/*</c> и <c>/metrics</c> исключены).
    /// </summary>
    public bool EnableRateLimiting { get; set; } = true;

    /// <summary>
    /// Максимальное число запросов с одного клиентского адреса за минутное окно.
    /// </summary>
    [Range(1, 1_000_000)]
    public int PermitLimitPerMinute { get; set; } = 600;

    /// <summary>
    /// Длина очереди ожидания Rate Limiter (<c>0</c> = мгновенный отказ <c>429 Too Many Requests</c> без блокировки потоков).
    /// </summary>
    [Range(0, 1000)]
    public int QueueLimit { get; set; } = 0;
}
