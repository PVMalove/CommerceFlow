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

    /// <summary>
    /// Лимит запросов в минуту на IP для политики <see cref="ProductsFlowRateLimitPolicies.StrictWrite"/> (checkout, деактивация).
    /// </summary>
    [Range(1, 1_000_000)]
    public int StrictWritePermitLimitPerMinute { get; set; } = 60;

    /// <summary>
    /// Лимит запросов в минуту на IP для политики <see cref="ProductsFlowRateLimitPolicies.Search"/> (полнотекстовый поиск).
    /// </summary>
    [Range(1, 1_000_000)]
    public int SearchPermitLimitPerMinute { get; set; } = 120;

    /// <summary>
    /// Лимит запросов в минуту на IP для политики <see cref="ProductsFlowRateLimitPolicies.Upload"/> (загрузка аудио и изображений).
    /// </summary>
    [Range(1, 1_000_000)]
    public int UploadPermitLimitPerMinute { get; set; } = 30;

    /// <summary>
    /// Лимит запросов в минуту на IP для политики <see cref="ProductsFlowRateLimitPolicies.Webhook"/> (входящий Telegram Webhook).
    /// </summary>
    [Range(1, 1_000_000)]
    public int WebhookPermitLimitPerMinute { get; set; } = 300;

    /// <summary>
    /// Включает разбор заголовков <c>X-Forwarded-For</c> и <c>X-Forwarded-Proto</c> перед Rate Limiter,
    /// чтобы за Kubernetes Ingress лимиты считались по реальному IP клиента, а не по IP Ingress-пода.
    /// </summary>
    public bool EnableForwardedHeaders { get; set; } = true;

    /// <summary>
    /// Максимальное число доверенных прокси-прыжков (по умолчанию <c>1</c> для одного слоя Ingress, защита от spoofing).
    /// </summary>
    [Range(1, 10)]
    public int ForwardLimit { get; set; } = 1;

    /// <summary>
    /// Список доверенных CIDR-подсетей или IP-адресов обратных прокси (по умолчанию приватные подсети RFC 1918 и loopback).
    /// </summary>
    public string[] KnownProxyNetworks { get; set; } =
    [
        "10.0.0.0/8",
        "172.16.0.0/12",
        "192.168.0.0/16",
        "127.0.0.0/8",
        "::1/128"
    ];
}
