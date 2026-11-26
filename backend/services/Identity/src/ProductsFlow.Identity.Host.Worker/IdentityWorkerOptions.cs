namespace ProductsFlow.Identity.Host.Worker;

/// <summary>Параметры подключения worker Identity и маршрута барьера Catalog.</summary>
public sealed class IdentityWorkerOptions
{
    /// <summary>URI брокера AMQP(S) с vhost.</summary>
    public Uri? Address
    {
        get;
        set;
    }

    /// <summary>Учётная запись RabbitMQ процесса Identity.</summary>
    public string Username
    {
        get;
        set;
    } = "";

    /// <summary>Пароль RabbitMQ из секрета.</summary>
    public string Password
    {
        get;
        set;
    } = "";

    /// <summary>Очередь владельцев, обслуживаемая Catalog.</summary>
    public string CatalogOwnerQueue
    {
        get;
        set;
    } = "catalog.user-events";

    /// <summary>Общий ключ подтверждений Catalog и Identity в Base64.</summary>
    public string DeactivationProofKey
    {
        get;
        set;
    } = "";

    /// <summary>Пауза восстановления соединения после сбоя.</summary>
    public TimeSpan ReconnectDelay
    {
        get;
        set;
    } = TimeSpan.FromSeconds(5);

    /// <summary>Пауза опроса пустого outbox.</summary>
    public TimeSpan PollInterval
    {
        get;
        set;
    } = TimeSpan.FromMilliseconds(250);
}
