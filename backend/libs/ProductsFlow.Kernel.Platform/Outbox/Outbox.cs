using System.Text.Json;
using ProductsFlow.Kernel.Domain.Abstractions;

namespace ProductsFlow.Kernel.Platform.Outbox;

/// <summary>
/// Имена обменников и преобразования записей надёжной отправки.
/// </summary>
public static class Outbox
{
    /// <summary>
    /// Имя обменника доменных событий ProductsFlow.
    /// </summary>
    public const string EventsExchange = "productsflow.events";

    /// <summary>
    /// Имя обменника команд ProductsFlow.
    /// </summary>
    public const string CommandsExchange = "productsflow.commands";

    /// <summary>
    /// Имя обменника неуспешных доставок ProductsFlow.
    /// </summary>
    public const string DeadLetterExchange = "productsflow.dlx";

    /// <summary>
    /// Вычисляет экспоненциальную задержку повторной отправки, ограниченную 300 секундами.
    /// </summary>
    /// <param name="attempts">Число попыток отправки, используемое для экспоненциальной задержки.</param>
    /// <returns>Интервал экспоненциальной задержки не более 300 секунд.</returns>
    public static TimeSpan ComputeBackoff(int attempts) =>
        TimeSpan.FromSeconds(Math.Min(Math.Pow(2, Math.Min(attempts - 1, 64)), 300));

    /// <summary>
    /// Создаёт запись outbox из события; идентификатор назначается хранилищем.
    /// </summary>
    /// <param name="domainEvent">Доменное событие для сохранения в outbox.</param>
    /// <param name="traceContext">Контекст трассировки; <c>null</c> означает его отсутствие.</param>
    /// <returns>Новая запись outbox с идентификатором <c>0</c> до вставки в хранилище.</returns>
    public static OutboxMessage FromEvent(IDomainEvent domainEvent, string? traceContext = null) => new(0,
        domainEvent.AggregateType, domainEvent.AggregateId, domainEvent.EventType, domainEvent.ToPayload(),
        domainEvent.OccurredOnUtc, TraceContext: traceContext);

    /// <summary>
    /// Извлекает traceparent и tracestate; при отсутствии контекста возвращает пустой словарь.
    /// </summary>
    /// <param name="value">Входное значение для проверки или преобразования; <c>null</c> означает отсутствие значения.</param>
    /// <returns>Словарь traceparent/tracestate; пустой словарь при отсутствии подходящих данных.</returns>
    public static IReadOnlyDictionary<string, string> DeserializeTraceContext(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return new Dictionary<string, string>();
        }

        try
        {
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind == JsonValueKind.String)
            {
                return new Dictionary<string, string>
                {
                    ["traceparent"] = document.RootElement.GetString()!
                };
            }

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new Dictionary<string, string>();
            }

            return document.RootElement.EnumerateObject()
                .Where(p => (p.Name is "traceparent" or "tracestate") && p.Value.ValueKind == JsonValueKind.String)
                .ToDictionary(p => p.Name, p => p.Value.GetString()!);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>
            {
                ["traceparent"] = value
            };
        }
    }
}
