using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProductsFlow.Kernel.Platform.Messaging;

/// <summary>
/// Конверт версионированной команды с идентификаторами дедупликации и корреляции.
/// </summary>
/// <param name="CommandId">Идентификатор команды для транспортной дедупликации.</param>
/// <param name="CommandType">Версионированное имя команды.</param>
/// <param name="CausationId">Идентификатор сообщения, вызвавшего событие или команду.</param>
/// <param name="CorrelationId">Идентификатор процесса; для саги совпадает с идентификатором заказа.</param>
/// <param name="Payload">Полезная нагрузка в формате межсервисного контракта.</param>
public sealed record CommandEnvelope(
    [property: JsonPropertyName("command_id")]
    Guid CommandId,
    [property: JsonPropertyName("command_type")]
    string CommandType,
    [property: JsonPropertyName("causation_id")]
    Guid CausationId,
    [property: JsonPropertyName("correlation_id")]
    string CorrelationId,
    [property: JsonPropertyName("payload")]
    JsonElement Payload)
{
    /// <summary>
    /// Разбирает конверт команды и проверяет совпадение его идентификатора и типа со свойствами AMQP.
    /// </summary>
    /// <param name="body">UTF-8 JSON исходного конверта команды.</param>
    /// <param name="messageId">AMQP MessageId; отсутствие или несовпадение с конвертом является ошибкой формата; <c>null</c> означает отсутствие значения.</param>
    /// <param name="messageType">AMQP Type; отсутствие или несовпадение с конвертом является ошибкой формата; <c>null</c> означает отсутствие значения.</param>
    /// <returns>Значение в формате, принятом сохранённым или межсервисным контрактом.</returns>
    /// <exception cref="FormatException">JSON-конверт повреждён, не содержит обязательных полей либо не совпадает со свойствами AMQP.</exception>
    public static CommandEnvelope Parse(ReadOnlySpan<byte> body, string? messageId, string? messageType)
    {
        try
        {
            using var document = JsonDocument.Parse(body.ToArray());
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("command_id", out var idValue) ||
                idValue.ValueKind != JsonValueKind.String || !Guid.TryParse(idValue.GetString(), out var id) ||
                !root.TryGetProperty("command_type", out var typeValue) ||
                typeValue.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("causation_id", out var causeValue) ||
                causeValue.ValueKind != JsonValueKind.String || !Guid.TryParse(causeValue.GetString(), out var cause) ||
                !root.TryGetProperty("correlation_id", out var correlationValue) ||
                correlationValue.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException("Invalid command envelope");
            }

            var type = typeValue.GetString()!;
            if (!string.Equals(messageId, id.ToString(), StringComparison.Ordinal) ||
                !string.Equals(messageType, type, StringComparison.Ordinal))
            {
                throw new FormatException("Command AMQP properties do not match its envelope");
            }

            return new(id, type, cause, correlationValue.GetString()!, payload.Clone());
        }
        catch (JsonException ex)
        {
            throw new FormatException("Invalid command envelope", ex);
        }
    }

    /// <summary>
    /// Кодирует конверт команды в UTF-8 JSON с проверкой объектной полезной нагрузки.
    /// </summary>
    /// <returns>UTF-8 JSON конверта команды.</returns>
    /// <exception cref="InvalidOperationException">Полезная нагрузка не является JSON-объектом.</exception>
    public byte[] Serialize()
    {
        if (Payload.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("Command payload must be an object");
        }

        return JsonSerializer.SerializeToUtf8Bytes(this);
    }
}
