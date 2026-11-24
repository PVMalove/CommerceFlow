using System.Diagnostics;
using System.Text;

namespace ProductsFlow.Messaging.RabbitMq.Events;

/// <summary>
/// Восстанавливает только traceparent/tracestate и создаёт Activity обработки входящего события.
/// </summary>
public sealed class RabbitMqEventTracing : IDisposable
{
    private readonly ActivitySource source = new("ProductsFlow.Messaging.RabbitMq.Events");

    /// <summary>
    /// Извлекает ограниченный набор заголовков трассировки.
    /// </summary>
    /// <param name="headers">AMQP-заголовки либо <c>null</c>.</param>
    /// <returns>Новый словарь без заголовков авторизации и прочих метаданных.</returns>
    public IReadOnlyDictionary<string, string> Read(IDictionary<string, object?>? headers)
    {
        var result = new Dictionary<string, string>();
        foreach (var key in new[] { "traceparent", "tracestate" })
        {
            if (headers is null || !headers.TryGetValue(key, out var raw))
            {
                continue;
            }

            var value = raw switch { byte[] bytes => Encoding.UTF8.GetString(bytes), string text => text, _ => null };
            if (value is not null && value.Length <= 512)
            {
                result[key] = value;
            }
        }

        return result;
    }

    /// <summary>
    /// Создаёт consumer-операцию с удалённым родителем при корректном W3C-контексте.
    /// </summary>
    /// <param name="trace">Разрешённые заголовки трассировки.</param>
    /// <returns>Activity либо <c>null</c>, если слушатель трассировки не подключён.</returns>
    public Activity? Start(IReadOnlyDictionary<string, string> trace)
    {
        trace.TryGetValue("traceparent", out var parent);
        trace.TryGetValue("tracestate", out var state);
        return ActivityContext.TryParse(parent, state, isRemote: true, out var context)
            ? this.source.StartActivity("consume_event", ActivityKind.Consumer, context)
            : this.source.StartActivity("consume_event", ActivityKind.Consumer);
    }

    /// <inheritdoc />
    public void Dispose() => this.source.Dispose();
}
