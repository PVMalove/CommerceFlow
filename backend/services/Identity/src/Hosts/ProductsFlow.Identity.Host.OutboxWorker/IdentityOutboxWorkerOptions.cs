namespace ProductsFlow.Identity.Host.OutboxWorker;

/// <summary>Параметры подключения outbox/barrier-воркера Identity к RabbitMQ и маршрута барьера Catalog.</summary>
public sealed class IdentityOutboxWorkerOptions
{
    /// <summary>Имя секции конфигурации по умолчанию (совместимо с <c>RabbitMq</c>).</summary>
    public const string SectionName = "RabbitMq";

    /// <summary>URI брокера AMQP(S) с vhost.</summary>
    public Uri? Address { get; set; }

    /// <summary>Учётная запись RabbitMQ процесса Identity Outbox Worker.</summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>Пароль RabbitMQ из секрета.</summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>Очередь владельцев, обслуживаемая Catalog.</summary>
    public string CatalogOwnerQueue { get; set; } = "catalog.user-events";

    /// <summary>Общий 32-байтный HMAC-ключ подтверждений Catalog и Identity в Base64.</summary>
    public string DeactivationProofKey { get; set; } = string.Empty;

    /// <summary>Пауза восстановления соединения после сбоя.</summary>
    public TimeSpan ReconnectDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Пауза опроса пустого outbox.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Размер пакета сообщений outbox за один цикл.</summary>
    public int BatchSize { get; set; } = 16;
}
