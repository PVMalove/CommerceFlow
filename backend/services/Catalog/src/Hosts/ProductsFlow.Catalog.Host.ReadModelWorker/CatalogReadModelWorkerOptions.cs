using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Catalog.Host.ReadModelWorker;

/// <summary>
/// Параметры выделенного 6-го хоста проекции событий <c>Catalog</c>, <c>Identity</c>, <c>Inventory</c> и <c>Order</c>
/// в кросс-сервисную PostgreSQL Read-Model БД (<c>catalog_product_cards</c>).
/// </summary>
public sealed class CatalogReadModelWorkerOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "CatalogReadModelWorker";

    /// <summary>
    /// Абсолютный AMQP(S)-адрес брокера RabbitMQ без учётных данных.
    /// </summary>
    [Required]
    public Uri? RabbitMqAddress
    {
        get;
        set;
    }

    /// <summary>
    /// Имя пользователя RabbitMQ.
    /// </summary>
    [Required]
    public string RabbitMqUsername
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Пароль RabbitMQ (исключён из логов и ошибок).
    /// </summary>
    [Required]
    public string RabbitMqPassword
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Имя durable quorum-очереди RabbitMQ для событий кросс-сервисной витрины.
    /// </summary>
    [Required]
    public string QueueName
    {
        get;
        set;
    } = "catalog.read-model-events";

    /// <summary>
    /// Порт внутреннего HTTP-сервера метрик Prometheus.
    /// </summary>
    [Range(1024, 65535)]
    public int MetricsPort
    {
        get;
        set;
    } = 9101;

    /// <summary>
    /// Задержка переподключения к брокеру при сбое в секундах.
    /// </summary>
    [Range(1, 300)]
    public int ReconnectDelaySeconds
    {
        get;
        set;
    } = 5;

    /// <summary>
    /// Упорядоченные этапы retry-очередей с TTL в миллисекундах перед переводом в DLQ.
    /// </summary>
    public Dictionary<string, int> RetryStages
    {
        get;
        set;
    } = new()
    {
        ["retry.5s"] = 5_000,
        ["retry.30s"] = 30_000,
        ["retry.2m"] = 120_000
    };
}
