namespace ProductsFlow.Catalog.OutboxWorker;

/// <summary>
/// Задаёт подключение брокера и ограничения фоновой публикации событий Catalog.
/// </summary>
public sealed class CatalogOutboxOptions
{
    /// <summary>
    /// Абсолютный AMQP(S)-адрес без учётных данных; vhost задаётся путём URI.
    /// </summary>
    public Uri? Address
    {
        get;
        set;
    }

    /// <summary>
    /// Имя пользователя RabbitMQ из конфигурации окружения.
    /// </summary>
    public string Username
    {
        get;
        set;
    } = "";

    /// <summary>
    /// Пароль RabbitMQ, исключённый из журналов и сообщений ошибок.
    /// </summary>
    public string Password
    {
        get;
        set;
    } = "";

    /// <summary>
    /// Максимальное число блокируемых строк за проход; допустимы значения от 1 до 1000.
    /// </summary>
    public int BatchSize
    {
        get;
        set;
    } = 50;

    /// <summary>Число независимых издателей на один процесс, каждый со своим каналом подтверждений.</summary>
    public int ParallelPublishers
    {
        get;
        set;
    } = 1;

    /// <summary>
    /// Предельное время ожидания подтверждения одной публикации; по умолчанию пять секунд.
    /// </summary>
    public TimeSpan PublishTimeout
    {
        get;
        set;
    } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Явный срок аренды пакета Outbox; <c>null</c> рассчитывает срок по размеру пакета и <see cref="PublishTimeout"/>.
    /// </summary>
    public TimeSpan? LeaseDuration
    {
        get;
        set;
    }

    /// <summary>
    /// Интервал опроса БД после каждого пакета; по умолчанию одна секунда.
    /// </summary>
    public TimeSpan PollInterval
    {
        get;
        set;
    } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Задержка восстановления после ошибки подключения или транзакции; по умолчанию пять секунд.
    /// </summary>
    public TimeSpan ReconnectDelay
    {
        get;
        set;
    } = TimeSpan.FromSeconds(5);
}
