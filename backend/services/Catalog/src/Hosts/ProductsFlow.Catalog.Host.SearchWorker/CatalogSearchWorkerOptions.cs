using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Catalog.Host.SearchWorker;

/// <summary>
/// Параметры фонового хоста индексации событий <c>Catalog</c> (<c>product.*.v2</c>) и <c>Identity</c> (<c>user.*.v1</c>) в OpenSearch.
/// </summary>
public sealed class CatalogSearchWorkerOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "CatalogSearchWorker";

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
    /// Пароль RabbitMQ (исключён из логов и сообщений об ошибках).
    /// </summary>
    [Required]
    public string RabbitMqPassword
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Имя durable quorum-очереди RabbitMQ для событий поиска.
    /// </summary>
    [Required]
    public string QueueName
    {
        get;
        set;
    } = "catalog.search-events";

    /// <summary>
    /// Порт внутреннего HTTP-сервера метрик Prometheus для воркера поиска.
    /// </summary>
    [Range(1024, 65535)]
    public int MetricsPort
    {
        get;
        set;
    } = 9100;

    /// <summary>
    /// Задержка перед повторным подключением к брокеру при разрыве соединения в секундах.
    /// </summary>
    [Range(1, 300)]
    public int ReconnectDelaySeconds
    {
        get;
        set;
    } = 5;

    /// <summary>
    /// Упорядоченные этапы retry-очередей с TTL в миллисекундах перед отправкой в DLQ.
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
