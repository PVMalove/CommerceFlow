using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ProductsFlow.Kernel.Platform.Outbox;

/// <summary>
/// Метрики Transactional Outbox (длительность захвата, публикации, фиксации и сквозной лаг commit → broker confirm)
/// со строго низкокардинальными тегами (без SQL-параметров и payload).
/// </summary>
public sealed class OutboxMetrics : IDisposable
{
    /// <summary>
    /// Имя <see cref="Meter"/> для подключения в OpenTelemetry / Prometheus.
    /// </summary>
    public const string MeterName = "ProductsFlow.Kernel.Platform.Outbox";

    private readonly Meter meter;
    private readonly Histogram<double> claimDurationMs;
    private readonly Histogram<double> publishDurationMs;
    private readonly Histogram<double> completeDurationMs;
    private readonly Histogram<double> commitToConfirmSeconds;
    private readonly Counter<long> messagesTotal;

    /// <summary>
    /// Инициализирует счётчики и гистограммы Transactional Outbox.
    /// </summary>
    public OutboxMetrics()
    {
        this.meter = new Meter(MeterName, "1.0.0");
        this.claimDurationMs = this.meter.CreateHistogram<double>(
            name: "outbox.claim.duration_ms",
            unit: "ms",
            description: "Длительность захвата пакета сообщений Outbox из БД.");
        this.publishDurationMs = this.meter.CreateHistogram<double>(
            name: "outbox.publish.duration_ms",
            unit: "ms",
            description: "Длительность публикации одного сообщения Outbox до broker confirm.");
        this.completeDurationMs = this.meter.CreateHistogram<double>(
            name: "outbox.complete.duration_ms",
            unit: "ms",
            description: "Длительность условной фиксации результатов пакета по токену аренды.");
        this.commitToConfirmSeconds = this.meter.CreateHistogram<double>(
            name: "outbox.commit_to_confirm.seconds",
            unit: "s",
            description: "Сквозная задержка от коммита события в БД до подтверждения брокером (SLO P99 <= 5s).");
        this.messagesTotal = this.meter.CreateCounter<long>(
            name: "outbox.messages.total",
            unit: "{message}",
            description: "Количество обработанных сообщений Outbox по исходам (confirmed/retry/partial_flush).");
    }

    /// <summary>
    /// Фиксирует длительность захвата пакета из БД.
    /// </summary>
    /// <param name="elapsedMs">Длительность в миллисекундах.</param>
    /// <param name="mode">Режим захвата (<c>leased</c> или <c>transactional</c>).</param>
    public void RecordClaim(double elapsedMs, string mode)
    {
        var tags = new TagList { { "mode", mode } };
        this.claimDurationMs.Record(elapsedMs, tags);
    }

    /// <summary>
    /// Фиксирует длительность и исход публикации одного сообщения в брокер.
    /// </summary>
    /// <param name="elapsedMs">Длительность публикации в миллисекундах.</param>
    /// <param name="confirmed">Подтвердил ли брокер публикацию.</param>
    /// <param name="commitToConfirmSeconds">Сквозной лаг от <c>occurred_at</c> до подтверждения, если подтверждено.</param>
    public void RecordPublish(double elapsedMs, bool confirmed, double? commitToConfirmSeconds)
    {
        var outcome = confirmed ? "confirmed" : "retry";
        var tags = new TagList { { "outcome", outcome } };
        this.publishDurationMs.Record(elapsedMs, tags);
        this.messagesTotal.Add(1, tags);

        if (confirmed && commitToConfirmSeconds.HasValue)
        {
            this.commitToConfirmSeconds.Record(Math.Max(0d, commitToConfirmSeconds.Value));
        }
    }

    /// <summary>
    /// Фиксирует длительность фиксации пакета результатов по аренде.
    /// </summary>
    /// <param name="elapsedMs">Длительность в миллисекундах.</param>
    /// <param name="partial">Признак частичного сброса пакета после прерывания.</param>
    public void RecordComplete(double elapsedMs, bool partial)
    {
        var tags = new TagList { { "partial", partial ? "true" : "false" } };
        this.completeDurationMs.Record(elapsedMs, tags);
        if (partial)
        {
            this.messagesTotal.Add(1, new TagList { { "outcome", "partial_flush" } });
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        this.meter.Dispose();
    }
}
