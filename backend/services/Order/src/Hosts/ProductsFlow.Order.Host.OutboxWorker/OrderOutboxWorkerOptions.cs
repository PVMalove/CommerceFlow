using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Order.Host.OutboxWorker;

/// <summary>
/// Параметры фонового воркера ретрансляции outbox-событий Order в Apache Kafka (<c>Host.OutboxWorker</c>).
/// </summary>
public sealed class OrderOutboxWorkerOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "OrderOutboxWorker";

    /// <summary>
    /// Признак активности цикла чтения <c>outbox_messages</c> и публикации в Kafka.
    /// </summary>
    public bool Enabled
    {
        get;
        set;
    } = true;

    /// <summary>
    /// Максимальный размер пакета записей, блокируемых через <c>FOR UPDATE SKIP LOCKED</c> за один цикл.
    /// </summary>
    [Range(1, 1000)]
    public int BatchSize
    {
        get;
        set;
    } = 50;

    /// <summary>
    /// Интервал опроса таблицы <c>outbox_messages</c> при пустой очереди в миллисекундах.
    /// </summary>
    [Range(50, 60000)]
    public int PollIntervalMilliseconds
    {
        get;
        set;
    } = 1000;

    /// <summary>
    /// Задержка перед повторной попыткой после сбоя чтения или публикации в секундах.
    /// </summary>
    [Range(1, 300)]
    public int ReconnectDelaySeconds
    {
        get;
        set;
    } = 5;
}
