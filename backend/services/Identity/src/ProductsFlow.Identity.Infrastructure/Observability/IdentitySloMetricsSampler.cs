using System.Diagnostics.Metrics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace ProductsFlow.Identity.Infrastructure.Observability;

/// <summary>Снимок SLO-метрик очередей деактивации, реактивации, сверки и outbox Identity.</summary>
/// <param name="PendingDeactivations">Количество незавершённых деактиваций.</param>
/// <param name="OldestPendingDeactivationAgeSeconds">Возраст старейшей незавершённой деактивации в секундах.</param>
/// <param name="PendingReactivations">Количество незавершённых реактиваций.</param>
/// <param name="OldestPendingReactivationAgeSeconds">Возраст старейшей незавершённой реактивации в секундах.</param>
/// <param name="PendingReconciliations">Количество незавершённых сверок Keycloak.</param>
/// <param name="UnpublishedOutboxMessages">Количество неопубликованных сообщений outbox.</param>
/// <param name="OldestUnpublishedOutboxAgeSeconds">Возраст старейшего неопубликованного сообщения outbox в секундах.</param>
public sealed record IdentitySloSnapshot(
    long PendingDeactivations,
    double OldestPendingDeactivationAgeSeconds,
    long PendingReactivations,
    double OldestPendingReactivationAgeSeconds,
    long PendingReconciliations,
    long UnpublishedOutboxMessages,
    double OldestUnpublishedOutboxAgeSeconds)
{
    /// <summary>Нулевой снимок до первого опроса БД.</summary>
    public static readonly IdentitySloSnapshot Empty = new(0, 0, 0, 0, 0, 0, 0);
}

/// <summary>
/// Асинхронно собирает SLO-метрики очередей Identity из PostgreSQL и публикует их через <see cref="ObservableGauge{T}"/>
/// без синхронного I/O во время скрапинга Prometheus / OTLP.
/// </summary>
public sealed partial class IdentitySloMetricsSampler : BackgroundService
{
    private const string SnapshotSql = """
                                       SELECT
                                           (SELECT count(*) FROM identity_deactivation_operations WHERE completed_at IS NULL),
                                           (SELECT COALESCE(GREATEST(0, EXTRACT(EPOCH FROM (now() - min(requested_at)))), 0)::double precision
                                            FROM identity_deactivation_operations WHERE completed_at IS NULL),
                                           (SELECT count(*) FROM identity_reactivation_operations WHERE completed_at IS NULL),
                                           (SELECT COALESCE(GREATEST(0, EXTRACT(EPOCH FROM (now() - min(requested_at)))), 0)::double precision
                                            FROM identity_reactivation_operations WHERE completed_at IS NULL),
                                           (SELECT count(*) FROM identity_keycloak_reconciliations WHERE completed_at IS NULL),
                                           (SELECT count(*) FROM outbox_messages WHERE published_at IS NULL),
                                           (SELECT COALESCE(GREATEST(0, EXTRACT(EPOCH FROM (now() - min(occurred_at)))), 0)::double precision
                                            FROM outbox_messages WHERE published_at IS NULL)
                                       """;

    private readonly NpgsqlDataSource source;
    private readonly TimeProvider clock;
    private readonly ILogger<IdentitySloMetricsSampler> logger;
    private readonly TimeSpan interval;
    private readonly Meter meter = new(IdentityLifecycleTelemetry.MeterName, "1.0.0");
    private volatile IdentitySloSnapshot snapshot = IdentitySloSnapshot.Empty;

    /// <summary>Создаёт фоновый сборщик SLO-метрик с заданным интервалом обновления.</summary>
    public IdentitySloMetricsSampler(
        NpgsqlDataSource source,
        TimeProvider clock,
        ILogger<IdentitySloMetricsSampler> logger,
        TimeSpan? interval = null)
    {
        this.source = source;
        this.clock = clock;
        this.logger = logger;
        this.interval = interval ?? TimeSpan.FromSeconds(15);
        this.meter.CreateObservableGauge(
            "identity.deactivation.pending.count",
            () => this.snapshot.PendingDeactivations,
            unit: "{operation}",
            description: "Количество незавершённых операций деактивации.");
        this.meter.CreateObservableGauge(
            "identity.deactivation.oldest_pending.age",
            () => this.snapshot.OldestPendingDeactivationAgeSeconds,
            unit: "s",
            description: "Возраст старейшей незавершённой операции деактивации.");
        this.meter.CreateObservableGauge(
            "identity.reactivation.pending.count",
            () => this.snapshot.PendingReactivations,
            unit: "{operation}",
            description: "Количество незавершённых операций реактивации.");
        this.meter.CreateObservableGauge(
            "identity.reactivation.oldest_pending.age",
            () => this.snapshot.OldestPendingReactivationAgeSeconds,
            unit: "s",
            description: "Возраст старейшей незавершённой операции реактивации.");
        this.meter.CreateObservableGauge(
            "identity.reconciliation.pending.count",
            () => this.snapshot.PendingReconciliations,
            unit: "{operation}",
            description: "Количество незавершённых сверок привязок и статусов Keycloak.");
        this.meter.CreateObservableGauge(
            "identity.outbox.unpublished.count",
            () => this.snapshot.UnpublishedOutboxMessages,
            unit: "{message}",
            description: "Количество неопубликованных сообщений в outbox Identity.");
        this.meter.CreateObservableGauge(
            "identity.outbox.oldest_unpublished.age",
            () => this.snapshot.OldestUnpublishedOutboxAgeSeconds,
            unit: "s",
            description: "Возраст старейшего неопубликованного сообщения в outbox Identity.");
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        this.meter.Dispose();
        base.Dispose();
    }

    /// <summary>Последний опубликованный снимок SLO-метрик.</summary>
    public IdentitySloSnapshot Current => this.snapshot;

    /// <summary>Выполняет один снимок SLO-метрик из PostgreSQL и обновляет показания gauges.</summary>
    public async Task<IdentitySloSnapshot> SampleOnceAsync(CancellationToken cancellationToken = default)
    {
        await using var command = this.source.CreateCommand(SnapshotSql);
        command.CommandTimeout = 5;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return this.snapshot;
        }

        var next = new IdentitySloSnapshot(
            PendingDeactivations: reader.GetInt64(0),
            OldestPendingDeactivationAgeSeconds: reader.GetDouble(1),
            PendingReactivations: reader.GetInt64(2),
            OldestPendingReactivationAgeSeconds: reader.GetDouble(3),
            PendingReconciliations: reader.GetInt64(4),
            UnpublishedOutboxMessages: reader.GetInt64(5),
            OldestUnpublishedOutboxAgeSeconds: reader.GetDouble(6));
        this.snapshot = next;
        return next;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SampleOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogSampleFailure(this.logger, exception.GetType().Name);
            }

            await Task.Delay(this.interval, this.clock, stoppingToken);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Identity SLO metrics sample failed ({ErrorType})")]
    private static partial void LogSampleFailure(ILogger logger, string errorType);
}
