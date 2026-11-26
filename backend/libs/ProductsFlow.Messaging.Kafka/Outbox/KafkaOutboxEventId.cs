using System.Security.Cryptography;
using System.Text;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Messaging.Kafka.Outbox;

/// <summary>
/// Детерминированный генератор <c>event-id</c> для записей Transactional Outbox, публикуемых в Apache Kafka.
/// Гарантирует неизменность заголовка <c>event-id</c> при повторных попытках отправки того же <see cref="OutboxMessage"/>.
/// </summary>
public static class KafkaOutboxEventId
{
    /// <summary>
    /// Вычисляет стабильный непустой <see cref="Guid"/> по полям <c>Id</c>, <c>AggregateId</c> и <c>EventType</c> через SHA-256 на стеке.
    /// </summary>
    /// <param name="message">Запись Transactional Outbox.</param>
    /// <returns>Детерминированный непустой <see cref="Guid"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="message"/> равен <c>null</c>.</exception>
    public static Guid CreateDeterministic(OutboxMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var material = $"{message.Id}:{message.AggregateId:D}:{message.EventType}";
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(material), hash);
        return new Guid(hash[..16]);
    }
}
