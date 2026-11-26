namespace ProductsFlow.Catalog.Worker;

/// <summary>
/// Параметры подключения consumer к RabbitMQ; строковое представление не содержит учётных данных.
/// </summary>
public sealed class CatalogWorkerOptions
{
    /// <summary>
    /// AMQP(S)-адрес брокера без учётных данных; vhost задаётся путём URI.
    /// </summary>
    public Uri? Address
    {
        get;
        set;
    }

    /// <summary>
    /// Имя пользователя RabbitMQ, получаемое из конфигурации окружения.
    /// </summary>
    public string Username
    {
        get;
        set;
    } = "";

    /// <summary>
    /// Пароль RabbitMQ; не журналируется и не включается в ошибки.
    /// </summary>
    public string Password
    {
        get;
        set;
    } = "";

    /// <summary>Общий ключ подтверждений Catalog и Identity в Base64.</summary>
    public string? DeactivationProofKey
    {
        get;
        set;
    }

    /// <summary>
    /// Имя durable quorum-очереди пользовательских событий Catalog.
    /// </summary>
    public string QueueName
    {
        get;
        set;
    } = "catalog.user-events";

    /// <summary>
    /// Задержка повторного подключения после сбоя; по умолчанию пять секунд.
    /// </summary>
    public TimeSpan ReconnectDelay
    {
        get;
        set;
    } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Суффиксы очередей повторов и TTL в миллисекундах; порядок словаря определяет порядок этапов.
    /// </summary>
    public Dictionary<string, int> RetryStages
    {
        get;
        set;
    } = new()
    {
        ["retry.5s"] = 5000, ["retry.30s"] = 30000, ["retry.2m"] = 120000
    };
}
