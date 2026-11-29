using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Observability.Core.Maintenance;

/// <summary>
/// Фоновый сервис периодической батчевой очистки (retention/pruning) опубликованных сообщений
/// Transactional Outbox и обработанных записей служебных очередей с экспортом OTel-метрик.
/// </summary>
/// <param name="pruners">Зарегистрированные очистители таблиц данного хоста.</param>
/// <param name="optionsMonitor">Динамические параметры хранения и размера пакетов.</param>
/// <param name="clock">Источник времени UTC.</param>
/// <param name="logger">Структурированный журнал очистки.</param>
public sealed class OutboxRetentionCleanupService(
    IEnumerable<IOutboxRetentionPruner> pruners,
    IOptionsMonitor<OutboxRetentionOptions> optionsMonitor,
    TimeProvider clock,
    ILogger<OutboxRetentionCleanupService> logger) : BackgroundService
{
    /// <summary>
    /// Имя OpenTelemetry-метра очистки очередей.
    /// </summary>
    public const string MeterName = "ProductsFlow.Outbox.Retention";

    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> PrunedRows = Meter.CreateCounter<long>(
        "outbox.retention.pruned_rows",
        unit: "{row}",
        description: "Количество удалённых устаревших обработанных строк outbox и служебных очередей.");

    private readonly IReadOnlyList<IOutboxRetentionPruner> prunerList = pruners?.ToArray()
        ?? throw new ArgumentNullException(nameof(pruners));

    /// <summary>
    /// Выполняет один проход батчевой очистки по всем зарегистрированным <see cref="IOutboxRetentionPruner"/>.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Суммарное количество удалённых строк за проход.</returns>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var options = optionsMonitor.CurrentValue;
        if (!options.Enabled || this.prunerList.Count == 0)
        {
            return 0;
        }

        var cutoff = clock.GetUtcNow().AddDays(-options.RetentionDays);
        var totalDeleted = 0;

        foreach (var pruner in this.prunerList)
        {
            var prunerDeleted = 0;
            for (var batch = 0; batch < options.MaxBatchesPerRun; batch++)
            {
                var deleted = await pruner.PruneAsync(cutoff, options.BatchSize, cancellationToken);
                prunerDeleted += deleted;
                if (deleted < options.BatchSize)
                {
                    break;
                }
            }

            if (prunerDeleted > 0)
            {
                PrunedRows.Add(prunerDeleted, new TagList { { "target", pruner.TargetName } });
                logger.LogInformation(
                    "Pruned {DeletedRows} processed rows from {RetentionTarget} older than {CutoffUtc:O}.",
                    prunerDeleted,
                    pruner.TargetName,
                    cutoff);
            }

            totalDeleted += prunerDeleted;
        }

        return totalDeleted;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var intervalMinutes = Math.Max(1, optionsMonitor.CurrentValue.IntervalMinutes);
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), clock, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Outbox retention cleanup cycle failed; will retry on next interval.");
            }
        }
    }
}
