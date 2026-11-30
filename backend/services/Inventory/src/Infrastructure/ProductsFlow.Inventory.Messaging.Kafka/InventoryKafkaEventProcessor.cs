using System.Text.Json;
using Confluent.Kafka;
using ProductsFlow.Messaging.Kafka.Serialization;

namespace ProductsFlow.Inventory.Messaging.Kafka;

/// <summary>
/// Постоянная ошибка контракта или полезной нагрузки входящего события Kafka (poison-pill):
/// повторная обработка того же сообщения бессмысленна, поэтому процессор изолирует его в <c>.dlq.v1</c>
/// и разрешает фиксацию offset без блокировки партиции.
/// </summary>
public sealed class InventoryInvalidPayloadException : Exception
{
    /// <summary>
    /// Машиночитаемый код причины отклонения полезной нагрузки.
    /// </summary>
    public string ReasonCode { get; }

    /// <summary>
    /// Создаёт исключение невалидной полезной нагрузки события Kafka.
    /// </summary>
    /// <param name="reasonCode">Краткий машиночитаемый код причины (например, <c>invalid_stock_projection</c>).</param>
    /// <param name="message">Описание нарушения контракта.</param>
    /// <param name="innerException">Исходное исключение парсинга или валидации.</param>
    public InventoryInvalidPayloadException(string reasonCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ReasonCode = string.IsNullOrWhiteSpace(reasonCode) ? "invalid_payload" : reasonCode;
    }
}

/// <summary>
/// Обработчик декодированного входящего события из топика Apache Kafka (<c>productsflow.inventory.events.v1</c>).
/// </summary>
public interface IInventoryKafkaEventHandler
{
    /// <summary>
    /// Применяет декодированный конверт события Inventory (например, обновляет документную проекцию MongoDB).
    /// </summary>
    /// <param name="envelope">Декодированный платформенный конверт Kafka.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task HandleAsync(KafkaEnvelope envelope, CancellationToken cancellationToken = default);
}

/// <summary>
/// Процессор входящих сообщений Apache Kafka для <c>Host.ReadModelWorker</c>:
/// различает невалидный конверт, невалидный payload (poison-pill → <c>.dlq.v1</c> с фиксацией offset)
/// и временный сбой зависимости (например, MongoDB → повтор без продвижения offset мимо необработанной записи).
/// </summary>
/// <param name="producer">Продюсер для перенаправления poison-pill в DLQ.</param>
/// <param name="metrics">Синглтон метрик Kafka.</param>
public sealed class InventoryKafkaEventProcessor(
    IInventoryEventProducer producer,
    InventoryKafkaMetrics metrics)
{
    /// <summary>
    /// Обрабатывает одно сообщение из партиции Kafka: декодирует, передаёт в <paramref name="handler"/>
    /// либо отправляет poison-pill (невалидный конверт или payload) в DLQ-топик.
    /// </summary>
    /// <param name="sourceTopic">Исходный топик.</param>
    /// <param name="message">Входящее сообщение <c>Confluent.Kafka</c>.</param>
    /// <param name="handler">Целевой обработчик валидного события.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns><c>true</c>, если offset можно фиксировать (успех либо подтверждённая DLQ-изоляция).</returns>
    public async Task<bool> ProcessAsync(
        string sourceTopic,
        Message<string, byte[]>? message,
        IInventoryKafkaEventHandler handler,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceTopic);
        ArgumentNullException.ThrowIfNull(handler);

        if (!KafkaMessageCodec.TryDecode(message, out var envelope, out var failureReason)
            || envelope is null)
        {
            await producer.PublishDeadLetterAsync(
                sourceTopic,
                message?.Key,
                message?.Value ?? Array.Empty<byte>(),
                failureReason ?? "invalid_envelope",
                cancellationToken);
            metrics.RecordConsumed(sourceTopic, "unknown", "dlq_invalid_envelope");
            return true;
        }

        try
        {
            await handler.HandleAsync(envelope, cancellationToken);
            metrics.RecordConsumed(sourceTopic, envelope.EventType, "success");
            return true;
        }
        catch (InventoryInvalidPayloadException invalidPayload)
        {
            await producer.PublishDeadLetterAsync(
                sourceTopic,
                message?.Key,
                message?.Value ?? Array.Empty<byte>(),
                $"invalid_payload:{invalidPayload.ReasonCode}",
                cancellationToken);
            metrics.RecordConsumed(sourceTopic, envelope.EventType, "dlq_invalid_payload");
            return true;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or KeyNotFoundException)
        {
            await producer.PublishDeadLetterAsync(
                sourceTopic,
                message?.Key,
                message?.Value ?? Array.Empty<byte>(),
                $"invalid_payload:{ex.GetType().Name}",
                cancellationToken);
            metrics.RecordConsumed(sourceTopic, envelope.EventType, "dlq_invalid_payload");
            return true;
        }
        catch (Exception)
        {
            // Временный сбой зависимости (например, MongoDB недоступна): offset НЕ продвигается.
            metrics.RecordConsumed(sourceTopic, envelope.EventType, "transient_failure");
            throw;
        }
    }
}
